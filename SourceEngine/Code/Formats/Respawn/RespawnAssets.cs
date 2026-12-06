using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Source1;

/// <summary>
/// Materials and textures from Titanfall 2's RPaks. Models and maps name materials; the RPaks hold them by GUID.
/// </summary>
internal sealed partial class RespawnAssets
{
	private static readonly uint Matl = RPakFile.FourCC( "matl" );
	private static readonly uint Txtr = RPakFile.FourCC( "txtr" );
	private static readonly uint Shds = RPakFile.FourCC( "shds" );
	private static readonly string[] MaterialSuffixes = ["_skn", "_fix", "_wld", "_gen", "_rgd"];

	private readonly BaseFileSystem _fileSystem;
	private readonly string _gameDirectory;
	private readonly List<string> _paks = [];
	private readonly Dictionary<ulong, (int Pak, RPakFile.Asset Asset)> _assets = [];
	private readonly ConcurrentDictionary<string, Material> _materials = new( StringComparer.OrdinalIgnoreCase );
	private readonly ConcurrentDictionary<string, bool> _effectCards = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// Whether a material is an atmosphere effect card: the unlit, distance-faded godrays, dust and haze sheets
	/// (shader sets "uberUnlit...Adf..."). They're left out of maps; they don't hold up outside the game's renderer.
	/// </summary>
	public bool IsEffectCard( Material material ) => material?.Name is { } name && _effectCards.ContainsKey( name );
	private readonly ConcurrentDictionary<ulong, Texture> _textures = new();
	private readonly ConcurrentDictionary<int, Lazy<PakData>> _extracted = new();
	private readonly object _timingLock = new();
	/// <summary>Paks decompressed so far and the time it took, for build timings.</summary>
	internal static int PakLoads;
	internal static double PakSeconds;

	private static readonly Regex PakNamePattern = new( @"^(?<family>.+?)(\((?<patch>\d+)\))?\.rpak$", RegexOptions.IgnoreCase );

	public int AssetCount => _assets.Count;
	public IReadOnlyList<string> Paks => _paks;

	/// <param name="fileSystem">The installation.</param>
	/// <param name="gameDirectory">The "r2" folder in it.</param>
	public RespawnAssets( BaseFileSystem fileSystem, string gameDirectory )
	{
		_fileSystem = fileSystem;
		_gameDirectory = gameDirectory;
		var directory = $"{gameDirectory}/paks/Win64";
		if ( !fileSystem.DirectoryExists( directory ) )
			return;

		// The game loads the newest pak of each family; patched ones rebuild their older pages from the chain below them.
		var families = new Dictionary<string, (int Patch, string Path)>( StringComparer.OrdinalIgnoreCase );
		foreach ( var name in fileSystem.FindFile( directory, "*.rpak" ) )
		{
			var path = $"{directory}/{name}";
			var match = PakNamePattern.Match( Path.GetFileName( path ) );
			if ( !match.Success )
				continue;
			var patch = match.Groups["patch"].Success ? int.Parse( match.Groups["patch"].Value ) : 0;
			var family = match.Groups["family"].Value;
			if ( !families.TryGetValue( family, out var current ) || current.Patch < patch )
				families[family] = (patch, path);
		}
		_paks.AddRange( families
			.OrderBy( f => !f.Key.Equals( "common", StringComparison.OrdinalIgnoreCase ) )
			.ThenBy( f => f.Key.EndsWith( "_loadscreen", StringComparison.OrdinalIgnoreCase ) )
			.ThenBy( f => f.Key, StringComparer.OrdinalIgnoreCase )
			.Select( f => f.Value.Path ) );

		var indexed = ReadIndexCache() ?? BuildIndex();
		for ( var i = 0; i < indexed.Length; i++ )
			foreach ( var asset in indexed[i] )
				_assets.TryAdd( asset.Guid, (i, asset) );
	}

	private RPakFile.Asset[][] BuildIndex()
	{
		var timer = System.Diagnostics.Stopwatch.StartNew();
		var indexed = new RPakFile.Asset[_paks.Count][];
		for ( var i = 0; i < _paks.Count; i++ )
		{
			try
			{
				indexed[i] = new RPakFile( _fileSystem, _paks[i] ).Assets.Where( a => a.Type == Matl || a.Type == Txtr ).ToArray();
			}
			catch ( Exception e ) when ( e is IOException or InvalidDataException or NotSupportedException )
			{
				Log.Warning( $"{_paks[i]}: RPak was not indexed: {e.Message}" );
				indexed[i] = [];
			}
		}
		Log.Info( $"Titanfall 2: indexed {_paks.Count} RPaks in {timer.Elapsed.TotalSeconds:0.0}s" );
		WriteIndexCache( indexed );
		return indexed;
	}

	private const int CacheVersion = 2;
	private const string CachePath = "sbox-mounts/r2-rpak-index.bin";

	private (string Path, long Length) Signature( string path ) => (Path.GetFileName( path ), _fileSystem.FileSize( path ));

	private RPakFile.Asset[][] ReadIndexCache()
	{
		try
		{
			if ( FileSystem.Data is not { } data || !data.FileExists( CachePath ) )
				return null;
			using var reader = new BinaryReader( data.OpenRead( CachePath ) );
			if ( reader.ReadInt32() != CacheVersion || reader.ReadInt32() != _paks.Count )
				return null;
			var indexed = new RPakFile.Asset[_paks.Count][];
			for ( var i = 0; i < _paks.Count; i++ )
			{
				if ( (reader.ReadString(), reader.ReadInt64()) != Signature( _paks[i] ) )
					return null;
				indexed[i] = new RPakFile.Asset[reader.ReadInt32()];
				for ( var j = 0; j < indexed[i].Length; j++ )
					indexed[i][j] = new RPakFile.Asset( reader.ReadUInt64(), reader.ReadUInt32(), reader.ReadInt32(),
						new RPakFile.PagePtr( reader.ReadInt32(), reader.ReadInt32() ), new RPakFile.PagePtr( reader.ReadInt32(), reader.ReadInt32() ),
						reader.ReadInt64(), reader.ReadInt32() );
			}
			return indexed;
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			return null;
		}
	}

	private void WriteIndexCache( RPakFile.Asset[][] indexed )
	{
		try
		{
			if ( FileSystem.Data is not { } data )
				return;
			data.CreateDirectory( "sbox-mounts" );
			using ( var writer = new BinaryWriter( data.OpenWrite( CachePath ) ) )
			{
				writer.Write( CacheVersion );
				writer.Write( _paks.Count );
				for ( var i = 0; i < _paks.Count; i++ )
				{
					var (name, length) = Signature( _paks[i] );
					writer.Write( name );
					writer.Write( length );
					writer.Write( indexed[i].Length );
					foreach ( var a in indexed[i] )
					{
						writer.Write( a.Guid );
						writer.Write( a.Type );
						writer.Write( a.Version );
						writer.Write( a.Header.Index );
						writer.Write( a.Header.Offset );
						writer.Write( a.Cpu.Index );
						writer.Write( a.Cpu.Offset );
						writer.Write( a.StarpakOffset );
						writer.Write( a.HeaderSize );
					}
				}
			}
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			Log.Trace( $"RPak index cache was not written: {e.Message}" );
		}
	}

	/// <summary>
	/// What materials and textures need from one pak, copied out so the decompressed pak (hundreds of MB, and its whole
	/// patch chain for a patched one) can go: material headers and texture lists, texture headers, names and permanent mips.
	/// </summary>
	private sealed class PakData
	{
		public string[] StarPaks;
		public readonly Dictionary<ulong, byte[]> MaterialHeaders = [];
		public readonly Dictionary<ulong, ulong[]> MaterialTextures = [];
		public readonly Dictionary<ulong, byte[]> MaterialConstants = [];
		public readonly Dictionary<ulong, string> ShaderSetNames = [];
		public readonly Dictionary<ulong, (byte[] Header, string Name, byte[] Mips)> Textures = [];
		public readonly Dictionary<string, UiImage> UiImages = new( StringComparer.OrdinalIgnoreCase );
		public readonly Dictionary<string, RuiAsset> Ruis = new( StringComparer.OrdinalIgnoreCase );
		public RuiFont[] Fonts;
	}

	private const int MaterialHeaderSize = 0xD0;
	/// <summary>The size of the game shaders' CBufUberStatic, the per-material constants.</summary>
	private const int UberStaticSize = 0xE0;

	/// <summary>A material's CBufUberStatic bytes, or null.</summary>
	public byte[] GetMaterialConstants( ulong guid ) => Extract( _assets[guid].Pak ).MaterialConstants?.GetValueOrDefault( guid );

	/// <summary>
	/// The name of a material's shader set (the material header's pointer at 0x90), e.g. "uberUnlitVcoltVcolaAdfAefAddNoCocNoTsaaSamp2_fix".
	/// Respawn names them after their features, so this is how a material says it's unlit, fades, scrolls or cuts out.
	/// </summary>
	public string GetShaderSetName( ulong material )
	{
		// Shader sets aren't indexed: they ship in the material's own pak or in common (the first pak).
		var pak = _assets[material].Pak;
		var set = BinaryPrimitives.ReadUInt64LittleEndian( Extract( pak ).MaterialHeaders[material].AsSpan( 0x90 ) );
		return Extract( pak ).ShaderSetNames?.GetValueOrDefault( set ) ?? (pak != 0 && _paks.Count > 0 ? Extract( 0 ).ShaderSetNames?.GetValueOrDefault( set ) : null);
	}
	private const int TextureHeaderSize = 56;

	/// <summary>Decompresses a pak once per session and keeps only its material and texture data.</summary>
	private PakData Extract( int index ) => _extracted.GetOrAdd( index, i => new Lazy<PakData>( () => Load( i ) ) ).Value;

	private PakData Load( int index )
	{
		{
			var timer = System.Diagnostics.Stopwatch.StartNew();
			var pak = new RPakFile( _fileSystem, _paks[index] );
			var data = new PakData { StarPaks = pak.StarPaks };
			foreach ( var asset in pak.Assets )
			{
				if ( asset.Type == Matl )
				{
					data.MaterialHeaders[asset.Guid] = pak.Read( asset.Header, MaterialHeaderSize ).ToArray();
					// The header points to the texture GUIDs at 0x98 and to a second list at 0xA0 that follows them, which bounds the first.
					var handles = pak.ReadPointer( asset.Header, 0x98 );
					var streaming = pak.ReadPointer( asset.Header, 0xA0 );
					var count = handles.Index == streaming.Index ? (streaming.Offset - handles.Offset) / 8 : 0;
					var guids = new ulong[Math.Max( count, 0 )];
					var bytes = count > 0 ? pak.Read( handles, count * 8 ) : default;
					for ( var i = 0; i < guids.Length; i++ )
						guids[i] = BinaryPrimitives.ReadUInt64LittleEndian( bytes[(i * 8)..] );
					data.MaterialTextures[asset.Guid] = guids;
					// The CPU page starts with a pointer to the material's CBufUberStatic constants, their size and a version.
					if ( asset.Cpu.IsValid )
					{
						var cpu = pak.Read( asset.Cpu, 16 );
						var constants = new RPakFile.PagePtr( BinaryPrimitives.ReadInt32LittleEndian( cpu ), BinaryPrimitives.ReadInt32LittleEndian( cpu[4..] ) );
						var size = BinaryPrimitives.ReadInt32LittleEndian( cpu[8..] );
						if ( constants.IsValid && size is >= UberStaticSize and <= 0x1000 )
							data.MaterialConstants[asset.Guid] = pak.Read( constants, size ).ToArray();
					}
				}
				else if ( asset.Type == Shds )
					data.ShaderSetNames[asset.Guid] = pak.ReadString( pak.ReadPointer( asset.Header, 8 ) ) ?? "";
				else if ( asset.Type == Txtr )
				{
					var header = pak.Read( asset.Header, TextureHeaderSize ).ToArray();
					var name = pak.ReadString( pak.ReadPointer( asset.Header, 8 ) ) ?? "";
					var mips = PermanentMipBytes( header ) is var size and > 0 ? pak.Read( asset.Cpu, size ).ToArray() : [];
					data.Textures[asset.Guid] = (header, name, mips);
				}
				else if ( asset.Type == Uimg )
					ReadUiImages( pak, asset, data.UiImages );
				else if ( asset.Type == Ui )
					ReadRui( pak, asset, data.Ruis );
				else if ( asset.Type == FontAsset )
					data.Fonts = ReadFonts( pak, asset );
			}
			lock ( _timingLock )
			{
				PakLoads++;
				PakSeconds += timer.Elapsed.TotalSeconds;
			}
			return data;
		}
	}

	/// <summary>How many bytes of a texture's permanent mips its CPU page holds (each mip padded to 16).</summary>
	private static int PermanentMipBytes( byte[] header )
	{
		var layout = TextureLayout.Read( header );
		if ( layout is null )
			return 0;
		var size = 0;
		for ( var mip = layout.Value.Streamed + layout.Value.Optional; mip < layout.Value.Total; mip++ )
			size += (layout.Value.SlicePitch( mip ) + 15) & ~15;
		return size;
	}

	/// <summary>Texture v8 header fields: size, format, and how many mips are permanent, streamed and optional.</summary>
	private readonly record struct TextureLayout( int Width, int Height, int SourceFormat, ImageFormat Format, int BlockBytes, int BlockSize,
		int Permanent, int Streamed, int Optional )
	{
		public int Total => Permanent + Streamed + Optional;

		public int SlicePitch( int mip ) => BlockBytes
			* ((Math.Max( 1, Width >> mip ) + BlockSize - 1) / BlockSize)
			* ((Math.Max( 1, Height >> mip ) + BlockSize - 1) / BlockSize);

		/// <summary>The layout, or null for formats and texture arrays this doesn't support.</summary>
		public static TextureLayout? Read( byte[] header )
		{
			int width = BinaryPrimitives.ReadUInt16LittleEndian( header.AsSpan( 0x10 ) );
			int height = BinaryPrimitives.ReadUInt16LittleEndian( header.AsSpan( 0x12 ) );
			int sourceFormat = BinaryPrimitives.ReadUInt16LittleEndian( header.AsSpan( 0x16 ) );
			var arraySize = Math.Max( 1, (int)header[0x1E] );
			var (format, blockBytes, blockSize) = GetFormat( sourceFormat );
			if ( format == ImageFormat.None || arraySize != 1 || width == 0 || height == 0 )
				return null;
			return new( width, height, sourceFormat, format, blockBytes, blockSize, header[0x21], header[0x22], header[0x1D] );
		}
	}

	/// <summary>Finds the RPak material for a model or map material name ("models/weapons/r101/r101").</summary>
	public bool TryFindMaterial( string name, out ulong guid )
	{
		name = NormalizeName( name );
		foreach ( var suffix in MaterialSuffixes )
		{
			guid = RPakFile.Guid( $"material/{name}{suffix}.rpak" );
			if ( _assets.TryGetValue( guid, out var entry ) && entry.Asset.Type == Matl )
				return true;
		}
		guid = 0;
		return false;
	}

	internal static string NormalizeName( string name )
	{
		name = name.Replace( '\\', '/' );
		if ( name.StartsWith( "materials/", StringComparison.OrdinalIgnoreCase ) )
			name = name[10..];
		if ( name.EndsWith( ".vmt", StringComparison.OrdinalIgnoreCase ) )
			name = name[..^4];
		return name;
	}

	/// <summary>A plain surface of one grey level, for a material the paks don't have.</summary>
	public Material SolidMaterial( string resourceName, float level, float gloss = 0.3f ) => _materials.GetOrAdd( resourceName, _ =>
	{
		var material = Material.Create( resourceName, "shaders/source1/r2_model.shader", anonymous: false );
		material.Set( "g_tColor", SolidTexture( level ) );
		material.Set( "g_tNormal", FlatNormal );
		material.Set( "g_tGloss", SolidTexture( gloss ) );
		material.Set( "g_tSpecular", SolidTexture( 0.04f ) );
		material.Set( "g_tEmissive", Texture.Black );
		foreach ( var attribute in new[] { "g_tOcclusion", "g_tCavity", "g_tOpacity", "g_tEmissiveMultiply" } )
			material.Set( attribute, Texture.White );
		return material;
	} );

	public Material LoadMaterial( string name, string resourceName )
	{
		if ( !TryFindMaterial( name, out var guid ) )
			return null;
		return _materials.GetOrAdd( resourceName, _ => CreateMaterial( guid, resourceName ) );
	}

	/// <summary>Texture GUIDs bound by a material, with the texture names that identify their slots.</summary>
	/// <summary>Decompresses the paks a material and its textures are in, about a second each, so creating it later doesn't.</summary>
	public void Warm( string name )
	{
		if ( TryFindMaterial( name, out var guid ) )
			GetMaterialTextures( guid );
	}

	public IReadOnlyList<(ulong Guid, string Name)> GetMaterialTextures( ulong guid ) =>
		GetMaterialTextureSlots( guid ).Textures.Select( t => (t.Guid, t.Name) ).ToList();

	private const int EmissiveSlot = 4;
	private const int EmissiveMultiplySlot = 17;
	private static readonly Regex UvChannelPattern = new( @"UV[1-4](?<channels>[0-3]+)(?=Samp|_)", RegexOptions.CultureInvariant );

	private (List<int> RawHandles, List<(int HandleIndex, ulong Guid, string Name)> Textures) GetMaterialTextureSlots( ulong guid )
	{
		var rawHandles = new List<int>();
		var textures = new List<(int HandleIndex, ulong Guid, string Name)>();
		var handles = Extract( _assets[guid].Pak ).MaterialTextures.GetValueOrDefault( guid ) ?? [];
		for ( var handleIndex = 0; handleIndex < handles.Length; handleIndex++ )
		{
			var texture = handles[handleIndex];
			if ( texture == 0 )
				continue;
			rawHandles.Add( handleIndex );
			if ( _assets.TryGetValue( texture, out var entry ) && entry.Asset.Type == Txtr
				&& Extract( entry.Pak ).Textures.TryGetValue( texture, out var data ) )
				textures.Add( (handleIndex, texture, data.Name) );
		}
		return (rawHandles, textures);
	}

	private static readonly (string Suffix, string Attribute)[] Slots =
	[
		("_col", "g_tColor"), ("_nml", "g_tNormal"), ("_gls", "g_tGloss"), ("_spc", "g_tSpecular"),
		("_ao", "g_tOcclusion"), ("_cav", "g_tCavity"), ("_ilm", "g_tEmissive"), ("_opa", "g_tOpacity"),
	];

	private static HashSet<string> ParseShaderFeatures( string name ) =>
		name is null ? [] : Regex.Matches( name.Split( '_' )[0], "[A-Z][a-z0-9]*" ).Select( m => m.Value ).ToHashSet();

	private Material CreateMaterial( ulong guid, string resourceName )
	{
		var material = Material.Create( resourceName, "shaders/source1/r2_model.shader", anonymous: false );
		var shaderSetName = GetShaderSetName( guid );
		var features = ParseShaderFeatures( shaderSetName );
		var boundSlots = new Dictionary<string, int>();
		var (rawHandles, textures) = GetMaterialTextureSlots( guid );
		var hasEmul = features.Contains( "Emul" );
		var hasEmit = features.Contains( "Emit" );
		foreach ( var (index, (handleIndex, texture, textureName)) in textures.Index() )
		{
			string attribute = null;
			if ( handleIndex == EmissiveMultiplySlot && hasEmul )
				attribute = "g_tEmissiveMultiply";
			else if ( Slots.FirstOrDefault( s => textureName.EndsWith( s.Suffix, StringComparison.OrdinalIgnoreCase ) ).Attribute is { } matched )
				attribute = matched;
			else if ( handleIndex == EmissiveSlot && hasEmit && !textures.Any( t => t.Name.EndsWith( "_ilm", StringComparison.OrdinalIgnoreCase ) ) )
				attribute = "g_tEmissive";
			// The first handle is the albedo even when its name lacks "_col" (e.g. foliage "..._mip0").
			else if ( index == 0 && !textures.Any( t => t.Name.EndsWith( "_col", StringComparison.OrdinalIgnoreCase ) ) )
				attribute = "g_tColor";
			if ( attribute is null || !boundSlots.TryAdd( attribute, handleIndex ) )
				continue;
			if ( LoadTexture( texture ) is { } loaded )
				material.Set( attribute, loaded );
		}
		if ( !boundSlots.ContainsKey( "g_tNormal" ) )
			material.Set( "g_tNormal", FlatNormal );
		foreach ( var (attribute, value) in new[] { ("g_tGloss", 0.3f), ("g_tSpecular", 0.04f), ("g_tEmissive", 0f) } )
			if ( !boundSlots.ContainsKey( attribute ) )
				material.Set( attribute, value == 0 ? Texture.Black : SolidTexture( value ) );
		foreach ( var attribute in new[] { "g_tColor", "g_tOcclusion", "g_tCavity", "g_tOpacity", "g_tEmissiveMultiply" } )
			if ( !boundSlots.ContainsKey( attribute ) )
				material.Set( attribute, Texture.White );
		if ( boundSlots.ContainsKey( "g_tEmissiveMultiply" ) )
			material.Set( "g_flR2EmissiveMultiply", 1f );
		ApplyRenderState( material, guid, boundSlots.ContainsKey( "g_tOpacity" ) );
		ApplyShaderFeatures( material, guid, shaderSetName, features, rawHandles, boundSlots );
		return material;
	}

	/// <summary>
	/// What the material's shader set does with its CBufUberStatic (see r2_model.shader), going by the feature names Respawn
	/// builds shader set names from: Unlit, Adf (alpha distance fade), Aef (alpha edge fade), Emit, Emul (emissive multiply),
	/// Opam (opacity multiply), Cut (alpha test), Uv1..3... (UV transforms, "a" when translation scrolls with time), and
	/// UV&lt;n&gt;&lt;digits&gt; (per-texture UV channel selectors in register order, with Emul's t17 immediately after t4).
	/// </summary>
	private void ApplyShaderFeatures( Material material, ulong guid, string name, HashSet<string> features, List<int> rawHandles, Dictionary<string, int> boundSlots )
	{
		var constants = GetMaterialConstants( guid );
		if ( name is null || constants is null )
			return;
		float F( int offset ) => BinaryPrimitives.ReadSingleLittleEndian( constants.AsSpan( offset ) );
		material.Set( "g_vR2AlbedoTint", new Vector4( F( 96 ), F( 100 ), F( 104 ), F( 108 ) ) );
		if ( features.Contains( "Unlit" ) && features.Contains( "Adf" ) )
		{
			_effectCards[material.Name] = true;
			material.Set( "g_flR2Hidden", 1f );
		}
		if ( features.Contains( "Unlit" ) )
			material.Set( "g_flR2Unlit", 1f );
		if ( features.Contains( "Emit" ) )
			material.Set( "g_vR2EmissiveTint", new Vector4( F( 160 ), F( 164 ), F( 168 ), F( 128 ) > 0 ? 1 : 0 ) );
		if ( features.Contains( "Aef" ) )
			material.Set( "g_vR2AlphaEdgeFade", new Vector4( F( 116 ), F( 120 ), F( 124 ), 1 ) );
		if ( features.Contains( "Adf" ) )
			material.Set( "g_vR2AlphaDistanceFade", new Vector3( F( 144 ), F( 148 ), 1 ) );
		if ( features.Contains( "Opam" ) )
			material.Set( "g_flUseColorAlpha", 1f );
		if ( features.Contains( "Cut" ) && F( 152 ) is > 0 and <= 1 )
			material.Set( "g_flR2AlphaReference", F( 152 ) );

		ApplyUvTransform( "Uv1", 0, "g_vR2UvRotScale", "g_vR2UvTranslate" );
		ApplyUvTransform( "Uv2", 24, "g_vR2Uv2RotScale", "g_vR2Uv2Translate" );
		ApplyUvTransform( "Uv3", 48, "g_vR2Uv3RotScale", "g_vR2Uv3Translate" );
		ApplyUvChannels( material, name, rawHandles, boundSlots );

		void ApplyUvTransform( string prefix, int offset, string rotScaleAttr, string translateAttr )
		{
			if ( !features.Any( f => f.StartsWith( prefix ) ) )
				return;
			var animated = features.Any( f => f.StartsWith( prefix ) && f.Contains( 'a' ) );
			material.Set( rotScaleAttr, new Vector4( F( offset ), F( offset + 4 ), F( offset + 8 ), F( offset + 12 ) ) );
			material.Set( translateAttr, new Vector3( F( offset + 16 ), F( offset + 20 ), animated ? 1 : 0 ) );
		}
	}

	private static void ApplyUvChannels( Material material, string shaderSetName, List<int> rawHandles, Dictionary<string, int> boundSlots )
	{
		var match = UvChannelPattern.Match( shaderSetName );
		if ( !match.Success )
			return;
		var channels = match.Groups["channels"].Value;
		if ( channels.Length != rawHandles.Count )
			return;

		// Emul (t17) sits immediately after _ilm (t4) in the shader set's UV selector order.
		static int ChannelOrder( int handleIndex ) => handleIndex == EmissiveMultiplySlot ? 9 : handleIndex * 2;
		float ChannelOf( string attribute )
		{
			if ( !boundSlots.TryGetValue( attribute, out var handleIndex ) )
				return -1f;
			var order = ChannelOrder( handleIndex );
			var slotOrderIndex = rawHandles.Count( candidate => ChannelOrder( candidate ) < order );
			return slotOrderIndex < channels.Length ? channels[slotOrderIndex] - '0' : -1f;
		}

		material.Set( "g_vR2SurfaceUvChannels", new Vector4(
			ChannelOf( "g_tColor" ), ChannelOf( "g_tNormal" ), ChannelOf( "g_tGloss" ), ChannelOf( "g_tSpecular" ) ) );
		material.Set( "g_vR2AuxUvChannels", new Vector4(
			ChannelOf( "g_tOcclusion" ), ChannelOf( "g_tCavity" ), ChannelOf( "g_tEmissive" ), ChannelOf( "g_tOpacity" ) ) );
		material.Set( "g_flR2EmissiveMultiplyUvChannel", ChannelOf( "g_tEmissiveMultiply" ) );
	}

	/// <summary>
	/// Blending, alpha testing and culling from the material's first D3D state (at 0x50): a blend word per render target
	/// (bit 1 enables it; bits 2-6 and 7-11 are the source and destination D3D11_BLEND values minus one), depth flags, raster flags.
	/// </summary>
	private void ApplyRenderState( Material material, ulong guid, bool hasOpacity )
	{
		var header = Extract( _assets[guid].Pak ).MaterialHeaders[guid];
		var state = header.AsSpan()[0x50..0x70];
		var blend = BinaryPrimitives.ReadUInt32LittleEndian( state );
		var rasterizer = BinaryPrimitives.ReadUInt16LittleEndian( state[0x16..] );
		// Bit 0x10 of the header's flags at 0xC0 marks alpha-tested materials (foliage, grilles, vista cards); their mask is the colour alpha
		// unless the material binds an _opa texture.
		var alphaTest = hasOpacity || (BinaryPrimitives.ReadUInt32LittleEndian( header.AsSpan()[0xC0..] ) & 0x10) != 0;
		const int One = 2;
		if ( (blend & 2) != 0 )
		{
			var additive = ((blend >> 7) & 31) + 1 == One;
			material.SetFeature( additive ? "F_ADDITIVE" : "F_TRANSLUCENT", 1 );
			if ( !hasOpacity )
				material.Set( "g_flUseColorAlpha", 1f );
		}
		else if ( alphaTest )
		{
			material.SetFeature( "F_ALPHA_TEST", 1 );
			if ( !hasOpacity )
				material.Set( "g_flUseColorAlpha", 1f );
		}
		if ( (rasterizer & 0b110) == 0b010 )
			material.SetFeature( "F_DOUBLE_SIDED", 1 );
		// Raster bit 0x10 is the decals' depth bias: set on every decal, poster and painted line, never on what they lie on.
		if ( (rasterizer & 0x10) != 0 )
			material.SetFeature( "F_R2_DECAL", 1 );
	}

	private static Texture flatNormal;
	private static Texture FlatNormal => flatNormal ??= Texture.Create( 1, 1 ).WithData( new byte[] { 128, 128, 255, 255 } ).Finish();
	private static readonly ConcurrentDictionary<float, Texture> solids = new();
	private static Texture SolidTexture( float value ) => solids.GetOrAdd( value, v =>
	{
		var b = (byte)Math.Round( v * 255 );
		return Texture.Create( 1, 1 ).WithData( new byte[] { b, b, b, 255 } ).Finish();
	} );

	public Texture LoadTexture( ulong guid ) => _textures.GetOrAdd( guid, CreateTexture );

	private static (ImageFormat Format, int BlockBytes, int BlockSize) GetFormat( int format ) => format switch
	{
		0 or 1 => (ImageFormat.DXT1, 8, 4),
		2 or 3 => (ImageFormat.DXT3, 16, 4),
		4 or 5 => (ImageFormat.DXT5, 16, 4),
		6 or 7 => (ImageFormat.ATI1N, 8, 4),
		8 or 9 => (ImageFormat.ATI2N, 16, 4),
		10 or 11 => (ImageFormat.BC6H, 16, 4),
		12 or 13 => (ImageFormat.BC7, 16, 4),
		14 => (ImageFormat.RGBA32323232F, 16, 1),
		20 => (ImageFormat.RGBA16161616F, 8, 1),
		31 or 32 => (ImageFormat.RGBA8888, 4, 1),
		_ => (ImageFormat.None, 0, 0),
	};

	/// <summary>
	/// Texture v8: mips are stored smallest first. Permanent mips sit in the asset's CPU page; streamed (largest) mips
	/// in the starpak at the asset's stream offset. Each mip is padded to 16 bytes.
	/// </summary>
	private Texture CreateTexture( ulong guid )
	{
		if ( !_assets.TryGetValue( guid, out var entry ) )
			return null;
		var pak = Extract( entry.Pak );
		var asset = entry.Asset;
		if ( !pak.Textures.TryGetValue( guid, out var texture ) || TextureLayout.Read( texture.Header ) is not { } layout )
		{
			Log.Trace( $"RPak texture {guid:X16}: its format or layer count is not supported." );
			return null;
		}
		var (width, height, format) = (layout.Width, layout.Height, layout.Format);
		var (permanent, streamed, optional, total) = (layout.Permanent, layout.Streamed, layout.Optional, layout.Total);
		int SlicePitch( int mip ) => layout.SlicePitch( mip );
		static int Align( int value ) => (value + 15) & ~15;

		// Streamed mips are only usable when their starpak is present; otherwise start from the largest permanent mip.
		var first = 0;
		string starpak = null;
		if ( streamed + optional > 0 )
		{
			starpak = asset.StarpakIndex >= 0 && asset.StarpakIndex < pak.StarPaks.Length
				? $"{_gameDirectory}/{pak.StarPaks[asset.StarpakIndex]}" : null;
			if ( starpak is null || !_fileSystem.FileExists( starpak ) || optional > 0 )
			{
				first = streamed + optional;
				starpak = null;
			}
		}

		var size = 0;
		for ( var mip = first; mip < total; mip++ )
			size += SlicePitch( mip );
		var data = new byte[size];
		var written = 0;
		var permanentOffset = 0;
		long streamOffset = asset.StarpakDataOffset;
		using var stream = starpak is null ? null : _fileSystem.OpenRead( starpak );
		for ( var mip = total - 1; mip >= first; mip-- )
		{
			var pitch = SlicePitch( mip );
			var destination = data.AsSpan( written, pitch );
			if ( mip >= streamed + optional )
			{
				texture.Mips.AsSpan( permanentOffset, pitch ).CopyTo( destination );
				permanentOffset += Align( pitch );
			}
			else
			{
				stream.Position = streamOffset;
				stream.ReadExactly( destination );
				streamOffset += Align( pitch );
			}
			written += pitch;
		}

		return new Texture2DBuilder()
			.WithFormat( format )
			.WithSize( Math.Max( 1, width >> first ), Math.Max( 1, height >> first ) )
			.WithData( data )
			.WithMips( total - first )
			.WithStaticUsage()
			.Finish();
	}
}
