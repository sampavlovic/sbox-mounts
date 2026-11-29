using System;
using System.Collections.Concurrent;
using FoxEngine.Formats;
using Num = System.Numerics;
using Parallel = Sandbox.Utility.Parallel;

namespace FoxEngine;

/// <summary>
/// A location's terrain as a mounted <see cref="TerrainStorage"/>: .htre tiles stitched into one heightmap, the
/// TerrainRender material atlas split into terrain materials and the per-tile splat weights into the control map.
/// </summary>
internal sealed class FoxTerrainLoader : ResourceLoader<FoxGameMount>
{
	const float BlockSize = 128; // metres, TerrainBlock.pos is the block centre
	const int AtlasCells = 4; // 4x4 atlas, last cell is a colour legend
	const int MaterialCount = AtlasCells * AtlasCells - 1;

	// Atlas mip 1 (512px per material) to keep VRAM sane, mip 0 doubles detail
	const int AtlasMip = 1;

	static readonly ulong TerrainBlock = FoxHashing.StrCode64( "TerrainBlock" );
	static readonly ulong TerrainRender = FoxHashing.StrCode64( "TerrainRender" );

	readonly FoxGameMount mount;
	readonly string location;

	/// <summary>The atlas cells as mounted terrain materials, registered beside this terrain.</summary>
	public FoxTerrainMaterialLoader[] Materials { get; }

	/// <summary>World position of the terrain's corner (inches), valid after loading.</summary>
	public Vector3 Origin { get; private set; }

	Dictionary<string, string> atlas;
	(byte[] Bcr, byte[] Nho)[] cells;
	int cellSize;

	public FoxTerrainLoader( FoxGameMount mount, string location )
	{
		this.mount = mount;
		this.location = location;
		Materials = Enumerable.Range( 0, MaterialCount ).Select( i => new FoxTerrainMaterialLoader( this, i ) ).ToArray();
	}

	protected override object Load()
	{
		var blocks = new Dictionary<string, (float X, float Z)>();
		atlas = new Dictionary<string, string>();

		foreach ( var (_, fox2) in FoxLevelLoader.ReadLevel( mount, location ) )
		{
			foreach ( var entity in fox2.Entities )
			{
				if ( entity.Class == TerrainBlock && fox2.Strings.TryGetValue( entity.Get<ulong>( "filePath" ), out var htre ) )
				{
					var pos = entity.Get<Num.Vector4>( "pos" );
					blocks[FoxGameMount.NormalizePath( htre )] = (pos.X, pos.Z);
				}
				else if ( entity.Class == TerrainRender )
				{
					// Atlas textures are path properties ending in _bsm/_nrm/_srm.ftex
					foreach ( var property in entity.Properties.Values.Where( p => p.Type == 12 ) )
					{
						if ( property.Values.FirstOrDefault() is ulong hash && fox2.Strings.TryGetValue( hash, out var texture ) && texture.Length > 9 )
							atlas.TryAdd( texture[^8..^5], texture );
					}
				}
			}
		}

		var parsed = new ConcurrentBag<(float X, float Z, HtreFile Tile)>();
		mount.ForEachLevelFile( p => p.StartsWith( $"assets/tpp/level/location/{location}/" ) && p.EndsWith( ".htre" ), ( path, data ) =>
		{
			if ( blocks.TryGetValue( path, out var block ) )
				parsed.Add( (block.X, block.Z, HtreFile.Read( data )) );
		} );

		var tiles = parsed.ToList();
		if ( tiles.Count == 0 )
			return null;

		int tileSize = tiles[0].Tile.Size;
		tiles.RemoveAll( t => t.Tile.Size != tileSize );

		float minX = tiles.Min( t => t.X ) - BlockSize / 2;
		float minZ = tiles.Min( t => t.Z ) - BlockSize / 2;
		int blocksAcross = (int)MathF.Round( Math.Max( tiles.Max( t => t.X ) - tiles.Min( t => t.X ), tiles.Max( t => t.Z ) - tiles.Min( t => t.Z ) ) / BlockSize ) + 1;
		int resolution = blocksAcross * tileSize;
		float low = tiles.Min( t => t.Tile.Heights.Min() );
		float high = tiles.Max( t => t.Tile.Heights.Max() );

		var storage = new TerrainStorage();
		storage.SetResolution( resolution );
		storage.TerrainSize = blocksAcross * BlockSize * FoxSpace.MetersToInches;
		storage.TerrainHeight = (high - low) * FoxSpace.MetersToInches;
		Origin = FoxSpace.Position( new( minX, low, minZ ) );

		// In atlas order, so the control map's material ids index them
		if ( HasAtlas )
			storage.Materials.AddRange( Materials.Select( m => GameResource.Load<TerrainMaterial>( m.Path ) ) );

		// Most used material fills tiles without splat data (outside the playable area)
		byte fallback = (byte)tiles.Where( t => t.Tile.MaterialIds is not null ).SelectMany( t => t.Tile.MaterialIds ).GroupBy( id => id ).OrderByDescending( g => g.Count() ).Select( g => g.Key ).FirstOrDefault();
		var hole = new CompactTerrainMaterial( 0, isHole: true ).Packed;
		storage.ControlMap.AsSpan().Fill( hole );

		// Tiles write disjoint parts of the maps
		Parallel.ForEach( tiles, t =>
		{
			var (x, z, tile) = t;
			int bx = (int)MathF.Round( (x - BlockSize / 2 - minX) / BlockSize );
			int bz = (int)MathF.Round( (z - BlockSize / 2 - minZ) / BlockSize );

			// Tile rows run along Fox +Z, columns along +X. Terrain is [y * res + x] with s&box X = Fox Z, Y = Fox X
			for ( int r = 0; r < tileSize; r++ )
			for ( int c = 0; c < tileSize; c++ )
			{
				int index = (bx * tileSize + c) * resolution + bz * tileSize + r;
				storage.HeightMap[index] = (ushort)((tile.Heights[r * tileSize + c] - low) / (high - low) * ushort.MaxValue);
				storage.ControlMap[index] = Splat( tile, r, c, fallback );
			}
		} );

		return storage;
	}

	bool HasAtlas => atlas is not null && atlas.ContainsKey( "bsm" ) && atlas.ContainsKey( "nrm" ) && atlas.ContainsKey( "srm" );

	/// <summary>Fox blends 4 materials per sample, s&amp;box 2: keep the two heaviest.</summary>
	static uint Splat( HtreFile tile, int row, int column, byte fallback )
	{
		if ( tile.Weights is null )
			return new CompactTerrainMaterial( Material( fallback ) ).Packed;

		int sample = (row * tile.Size + column) * 4, quadrant = tile.QuadrantOf( row, column ) * 4;
		int first = 0, second = 1;
		for ( int i = 1; i < 4; i++ )
		{
			if ( tile.Weights[sample + i] > tile.Weights[sample + first] ) { second = first; first = i; }
			else if ( tile.Weights[sample + i] > tile.Weights[sample + second] ) second = i;
		}

		int w1 = tile.Weights[sample + first], w2 = tile.Weights[sample + second];
		byte blend = (byte)(w1 + w2 == 0 ? 0 : w2 * 255 / (w1 + w2));
		return new CompactTerrainMaterial( Material( tile.MaterialIds[quadrant + first] ), Material( tile.MaterialIds[quadrant + second] ), blend ).Packed;
	}

	static byte Material( byte id ) => (byte)Math.Min( (int)id, MaterialCount - 1 );

	/// <summary>
	/// One atlas cell repacked as terrain textures. BCR: albedo + roughness (SRM green). NHO: normal XY (Fox DXT5nm keeps
	/// X in alpha, Y in green, Y+ up like ours), flat height, no AO. All cells are cut out the first time one is asked for.
	/// </summary>
	internal (byte[] Bcr, byte[] Nho, int Size) Cell( int index )
	{
		lock ( Materials )
		{
			if ( cells is null )
			{
				if ( !HasAtlas )
					throw new InvalidOperationException( $"{location} has no terrain atlas (load its terrain first)" );

				var atlases = new (byte[] Rgba, int Size)[3];
				Parallel.For( 0, 3, i => atlases[i] = ReadAtlas( atlas[i switch { 0 => "bsm", 1 => "nrm", _ => "srm" }] ) );
				var ((colour, size), (normal, _), (specular, _)) = (atlases[0], atlases[1], atlases[2]);
				int cell = size / AtlasCells;

				var packed = new (byte[] Bcr, byte[] Nho)[MaterialCount];
				Parallel.For( 0, MaterialCount, k =>
				{
					var bcr = new byte[cell * cell * 4];
					var nho = new byte[cell * cell * 4];
					for ( int y = 0; y < cell; y++ )
					for ( int x = 0; x < cell; x++ )
					{
						int src = (((k / AtlasCells) * cell + y) * size + (k % AtlasCells) * cell + x) * 4, dst = (y * cell + x) * 4;
						bcr[dst] = colour[src]; bcr[dst + 1] = colour[src + 1]; bcr[dst + 2] = colour[src + 2]; bcr[dst + 3] = specular[src + 1];
						nho[dst] = normal[src + 3]; nho[dst + 1] = normal[src + 1]; nho[dst + 2] = 128; nho[dst + 3] = 255;
					}

					packed[k] = (bcr, nho);
				} );

				cells = packed;
				cellSize = cell;
			}

			return (cells[index].Bcr, cells[index].Nho, cellSize);
		}
	}

	(byte[] Rgba, int Size) ReadAtlas( string path )
	{
		if ( !mount.TryGetEntry( FoxHashing.PathHash( path ), out var entry ) )
			throw new InvalidOperationException( $"Missing terrain atlas {path}" );

		var data = entry.ReadAllBytes();
		var ftex = FtexFile.Read( data );
		var mip = ftex.MipMaps.First( m => m.Index == AtlasMip );
		var file = mount.ReadFtexsFile( entry, data, mip.FtexsFileNumber ) ?? throw new InvalidOperationException( $"Missing .ftexs for {path}" );

		int size = ftex.Width >> AtlasMip;
		var blocks = new byte[mip.DecompressedSize];
		FtexFile.ReadMip( mip, file, blocks );
		return (Dxt.Decode( blocks, size, size, ftex.PixelFormat == 4 ), size);
	}
}

/// <summary>
/// One terrain atlas cell as a mounted <see cref="TerrainMaterial"/>. A terrain material takes its textures from
/// <c>{name}_tmat_bcr.generated.vtex</c> and <c>_nho</c> beside its own path when it loads, and has no other way to be
/// given them; so this names its runtime textures exactly what that lookup asks for, before handing the material over.
/// </summary>
internal sealed class FoxTerrainMaterialLoader( FoxTerrainLoader terrain, int index ) : ResourceLoader<FoxGameMount>
{
	// Calibration knob: metres covered by one repeat of a detail material
	const float DetailRepeatMeters = 4;

	// Held so the textures, only weakly indexed by name, live until the material has loaded them
	Texture bcr, nho;

	protected override object Load()
	{
		var (bcrData, nhoData, size) = terrain.Cell( index );
		bcr = Texture.Create( size, size ).WithName( Generated( "bcr" ) ).WithData( bcrData ).WithMips().Finish();
		nho = Texture.Create( size, size ).WithName( Generated( "nho" ) ).WithData( nhoData ).WithMips().Finish();

		// Shader tiles every 32 units * UVScale. NoTiling is the shader's seamless sampling, hides the repeat
		return new TerrainMaterial { UVScale = DetailRepeatMeters * FoxSpace.MetersToInches / 32, NoTiling = true };
	}

	// The same path TerrainMaterial builds from its resource path, which is this loader's
	string Generated( string kind ) => System.IO.Path.Combine( System.IO.Path.GetDirectoryName( Path ), $"{System.IO.Path.GetFileNameWithoutExtension( Path )}_tmat_{kind}.generated.vtex" );
}
