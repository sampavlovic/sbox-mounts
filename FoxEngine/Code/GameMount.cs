using System;
using FoxEngine.Formats;
using Parallel = Sandbox.Utility.Parallel;

namespace FoxEngine;

/// <summary>
/// Metal Gear Solid V: The Phantom Pain. Every QAR archive under master/ is indexed at mount time, packages (.fpk/.fpkd)
/// only have their name tables read. Models, level files and collision live inside packages, textures are QAR entries.
/// </summary>
public class FoxGameMount : BaseGameMount
{
	public override string Ident => "mgsvtpp";
	public override string Title => "Metal Gear Solid V: The Phantom Pain";
	public override long? SteamAppId => AppId;

	const long AppId = 287700;

	BaseFileSystem master;
	readonly Dictionary<ulong, QarEntryRef> _entries = new();
	readonly Dictionary<ulong, FoxTextureLoader> _textures = new();
	readonly Dictionary<string, FoxModelLoader> _models = new();
	readonly Dictionary<string, (QarEntryRef Package, FpkFile.Entry File)> _levelFiles = new();

	// Packages held open while a level loads, null otherwise
	Dictionary<QarEntryRef, PackageReader> _packages;

	protected override void Initialize( InitializeContext context )
	{
		if ( !context.IsAppInstalled( AppId ) )
			return;

		var app = context.GetFileSystem( AppId );
		if ( app is null || !app.DirectoryExists( "master" ) )
			return;

		master = app.CreateSubSystem( "master" );

		// Only gives readable file names (everything resolves by hash), but asset paths depend on it so it ships with the project.
		// Union of the old bundled list and https://github.com/TinManTex/mgsv-lookup-strings GzsTool/qar_dictionary.txt
		const string dictionary = "data/foxengine/dictionaries/qar_dictionary.txt";
		if ( FileSystem.Mounted.FileExists( dictionary ) )
			FoxHashing.LoadDictionary( FileSystem.Mounted.ReadAllText( dictionary ).Split( '\n' ) );

		IsInstalled = true;
	}

	protected override Task Mount( MountContext context )
	{
		Shutdown();

		// Later archives win: deeper ones are patches (0/, 1/MGSVTUPDATE...), and 00.dat beats 01.dat
		var paths = master.FindFile( "/", "*.dat", recursive: true )
			.OrderBy( p => p.Count( c => c == '/' ) )
			.ThenByDescending( p => p, StringComparer.OrdinalIgnoreCase )
			.ToArray();

		// Reading entry tables is independent per archive: read in parallel, merge in priority order
		var archives = new QarArchive[paths.Length];
		Parallel.For( 0, paths.Length, i =>
		{
			var path = paths[i];
			try
			{
				bool qar;
				using ( var stream = master.OpenRead( path ) )
					qar = QarArchive.IsQar( stream );

				if ( qar )
					archives[i] = new QarArchive( path, () => master.OpenRead( path ) );
			}
			catch ( Exception e )
			{
				Log.Warning( $"Failed to mount '{path}': {e.Message}" );
			}
		} );

		var priority = new Dictionary<QarArchive, int>();
		foreach ( var archive in archives.Where( a => a is not null ) )
		{
			priority[archive] = priority.Count;
			foreach ( var entry in archive.Entries )
				_entries[entry.Hash] = new QarEntryRef( archive, entry, NormalizePath( entry.FilePath ) );
		}

		foreach ( var entry in _entries.Values )
		{
			if ( entry.Path.EndsWith( ".ftex" ) )
			{
				var loader = new FoxTextureLoader( this, entry );
				context.Add( ResourceType.Texture, entry.Path, loader );
				_textures[entry.Entry.Hash] = loader;
			}
			else
			{
				context.Add( ResourceType.Binary, entry.Path, new FoxBinaryLoader( entry ) );
			}
		}

		// Models and level data live inside packages. Name tables read in parallel, then merged in archive
		// priority order so a file in several packages ends up with the winning archive's copy
		var packages = _entries.Values.Where( e => e.Path.EndsWith( ".fpk" ) || e.Path.EndsWith( ".fpkd" ) ).OrderBy( e => priority[e.Archive] ).ToArray();
		var contents = new List<FpkFile.Entry>[packages.Length];
		Parallel.For( 0, packages.Length, i =>
		{
			try
			{
				using var stream = packages[i].Open();
				contents[i] = FpkFile.ReadEntries( stream );
			}
			catch ( Exception e )
			{
				Log.Warning( $"Failed to read package '{packages[i].Path}': {e.Message}" );
			}
		} );

		var fmdls = new Dictionary<string, (QarEntryRef, FpkFile.Entry)>();
		var geoms = new Dictionary<string, (QarEntryRef, FpkFile.Entry)>();
		for ( int i = 0; i < packages.Length; i++ )
		{
			foreach ( var file in contents[i] ?? [] )
			{
				var path = NormalizePath( file.Path );
				if ( path.EndsWith( ".fmdl" ) )
					fmdls[path] = (packages[i], file);
				else if ( path.EndsWith( ".geom" ) )
					geoms[path] = (packages[i], file);
				else if ( path.StartsWith( "assets/tpp/level/location/" ) && (path.EndsWith( ".fox2" ) || path.EndsWith( ".htre" ) || path.EndsWith( ".geoms" )) )
					_levelFiles[path] = (packages[i], file);
			}
		}

		// A model carries the collision of the .geom beside it. A .geom without a model is collision placed on its own
		foreach ( var (path, fmdl) in fmdls )
			_models[path] = new FoxModelLoader( this, fmdl, geoms.TryGetValue( path[..^5] + ".geom", out var geom ) ? geom : null );

		foreach ( var (path, geom) in geoms )
		{
			if ( !fmdls.ContainsKey( path[..^5] + ".fmdl" ) )
				_models[path] = new FoxModelLoader( this, null, geom );
		}

		foreach ( var (path, loader) in _models )
			context.Add( ResourceType.Model, path, loader );

		// Each location with level data is a mounted scene, with a mounted terrain where it has terrain tiles
		foreach ( var location in _levelFiles.Keys.Where( p => p.Contains( "/block_" ) ).Select( p => p.Split( '/' )[4] ).Distinct() )
		{
			FoxTerrainLoader terrain = null;
			if ( _levelFiles.Keys.Any( p => p.StartsWith( $"assets/tpp/level/location/{location}/" ) && p.EndsWith( ".htre" ) ) )
			{
				terrain = new FoxTerrainLoader( this, location );
				context.Add( ResourceType.GameResource, $"levels/{location}.terrain", terrain );
				for ( int i = 0; i < terrain.Materials.Length; i++ )
					context.Add( ResourceType.GameResource, $"levels/{location}_terrain/{i}.tmat", terrain.Materials[i] );
			}

			var collision = new FoxLevelCollisionLoader( this, location );
			context.Add( ResourceType.Model, $"levels/{location}_collision", collision );
			context.Add( ResourceType.Scene, $"levels/{location}.scene", new FoxLevelLoader( this, location, terrain, collision ) );
		}

		IsMounted = true;
		return Task.CompletedTask;
	}

	protected override void Shutdown()
	{
		_entries.Clear();
		_textures.Clear();
		_models.Clear();
		_levelFiles.Clear();
	}

	internal bool TryGetEntry( ulong hash, out QarEntryRef entry ) => _entries.TryGetValue( hash, out entry );

	internal string GetTexturePath( ulong hash ) => _textures.TryGetValue( hash, out var loader ) ? loader.Path : null;

	/// <summary>Mount path of a texture by its game path (e.g. "/Assets/tpp/.../x.ftex"), null if it isn't there.</summary>
	internal string GetTexturePath( string ftexPath ) => GetTexturePath( FoxHashing.PathHash( ftexPath ) );

	/// <summary>
	/// Reads the pixel data of textures in parallel, ahead of the Texture.Load calls that create them on the calling
	/// thread. Returns their loaders so data nothing came for can be discarded.
	/// </summary>
	internal FoxTextureLoader[] ReadTexturesAhead( IEnumerable<ulong> hashes )
	{
		var loaders = hashes.Distinct().Select( h => _textures.GetValueOrDefault( h ) ).Where( l => l is not null ).ToArray();
		Parallel.ForEach( loaders, l => l.ReadAhead() );
		return loaders;
	}

	/// <summary>A texture's mip data file: the .ftex itself (0) or its sibling .N.ftexs (same path hash), null if missing.</summary>
	internal byte[] ReadFtexsFile( QarEntryRef ftex, byte[] ftexData, byte number ) =>
		number == 0 ? ftexData : TryGetEntry( FoxHashing.WithExtension( ftex.Entry.Hash, $"{number}.ftexs" ), out var entry ) ? entry.ReadAllBytes() : null;

	/// <summary>Mount path of the model for a game .fmdl or .geom path, null if there's none.</summary>
	internal string GetModelPath( string path ) => _models.TryGetValue( NormalizePath( path ), out var loader ) ? loader.Path : null;

	/// <summary>
	/// A file from a package. A level's models are spread over a hundred or so packages, each model behind everything
	/// stored before it: while a level loads (<see cref="KeepPackagesOpen"/>) they share one pass over each package.
	/// </summary>
	internal byte[] ReadPackaged( QarEntryRef package, FpkFile.Entry file )
	{
		lock ( _models )
		{
			if ( _packages is not null )
			{
				if ( !_packages.TryGetValue( package, out var reader ) )
					_packages[package] = reader = new PackageReader( package );

				return reader.Read( file );
			}
		}

		using var stream = package.Open();
		return FpkFile.ReadEntry( stream, file );
	}

	internal void KeepPackagesOpen( bool keep )
	{
		lock ( _models )
		{
			foreach ( var reader in _packages?.Values.ToArray() ?? [] )
				reader.Dispose();

			_packages = keep ? new() : null;
		}
	}

	/// <summary>
	/// Runs <paramref name="body"/> (in parallel, must be thread safe) on every level .fox2/.htre/.geoms whose path passes
	/// <paramref name="filter"/>. Each package is inflated once; a file that throws is logged and skipped.
	/// </summary>
	internal void ForEachLevelFile( Func<string, bool> filter, Action<string, byte[]> body )
	{
		var packages = _levelFiles.Where( f => filter( f.Key ) ).GroupBy( f => f.Value.Package ).ToArray();
		Parallel.ForEach( packages, files =>
		{
			try
			{
				// Packages are forward-only streams, inflate up to the last file we need
				using var stream = files.Key.Open();
				var data = new byte[files.Max( f => f.Value.File.Offset + f.Value.File.Size )];
				stream.ReadExactly( data );

				foreach ( var (path, (_, file)) in files )
				{
					try { body( path, data.AsSpan( file.Offset, file.Size ).ToArray() ); }
					catch ( Exception e ) { Log.Warning( $"Skipping '{path}': {e.Message}" ); }
				}
			}
			catch ( Exception e )
			{
				Log.Warning( $"Failed to read package '{files.Key.Path}': {e.Message}" );
			}
		} );
	}

	internal static string NormalizePath( string path ) => path.Replace( '\\', '/' ).TrimStart( '/' ).ToLowerInvariant();
}

/// <summary>
/// Fox is right-handed Y-up metres, s&amp;box right-handed Z-up inches. (x, y, z) -> (z, x, y) is a rotation, not a mirror.
/// </summary>
internal static class FoxSpace
{
	public const float MetersToInches = 39.3701f;

	/// <summary>The rotation from Fox axes to s&amp;box axes: 120 degrees about (1, 1, 1), x -> y -> z -> x.</summary>
	public static readonly Rotation Axes = new( 0.5f, 0.5f, 0.5f, 0.5f );

	public static Vector3 Position( System.Numerics.Vector3 v ) => Direction( v ) * MetersToInches;
	public static Vector3 Direction( System.Numerics.Vector3 v ) => new( v.Z, v.X, v.Y );
	public static Rotation Rotation( System.Numerics.Quaternion q ) => new( q.Z, q.X, q.Y, q.W );
}

internal readonly record struct QarEntryRef( QarArchive Archive, QarEntry Entry, string Path )
{
	public Stream Open() => Archive.OpenEntryStream( Entry );

	public byte[] ReadAllBytes()
	{
		// Sized up front: growing the buffer and copying it back out made three times the file in garbage
		using var stream = Open();
		using var ms = new MemoryStream( (int)Entry.UncompressedSize );
		stream.CopyTo( ms );
		return ms.Length == ms.Capacity ? ms.GetBuffer() : ms.ToArray();
	}
}

/// <summary>
/// A package inflated front to back on demand: reading a later file carries on from where the last read stopped,
/// instead of every file inflating everything before it again.
/// </summary>
internal sealed class PackageReader( QarEntryRef package ) : IDisposable
{
	readonly Stream stream = package.Open();
	byte[] data = new byte[1 << 16];
	int length;

	public byte[] Read( FpkFile.Entry file )
	{
		int end = file.Offset + file.Size;
		if ( end > length )
		{
			if ( end > data.Length )
				Array.Resize( ref data, Math.Max( end, data.Length * 2 ) );

			stream.ReadExactly( data, length, end - length );
			length = end;
		}

		return data.AsSpan( file.Offset, file.Size ).ToArray();
	}

	public void Dispose() => stream.Dispose();
}

internal sealed class FoxBinaryLoader( QarEntryRef entry ) : ResourceLoader<FoxGameMount>
{
	protected override object Load() => entry.ReadAllBytes();
}
