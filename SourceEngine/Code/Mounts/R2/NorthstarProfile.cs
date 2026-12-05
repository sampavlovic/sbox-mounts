using System;
using System.Text.Json;

namespace Source1.R2;

/// <summary>The data-only search order for one local Northstar profile, relative to the Steam filesystem.</summary>
internal sealed class NorthstarProfile( IReadOnlyList<string> modRoots )
{
	private const string DefaultDirectory = "R2Northstar";
	internal IReadOnlyList<string> ModRoots { get; } = modRoots;

	private const int MaxManifestBytes = 4 * 1024 * 1024;
	private const string VpkPrefix = "english";
	private const string VpkSuffix = ".bsp.pak000_dir.vpk";
	private static readonly JsonDocumentOptions JsonOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
	private sealed record Mod( string Root, string Name, int Priority );

	internal static bool Exists( BaseFileSystem fs ) => fs.DirectoryExists( DefaultDirectory );

	internal static NorthstarProfile Read( BaseFileSystem fs )
	{
		using var enabled = ReadObject( fs, $"{DefaultDirectory}/enabledmods.json" );
		if ( enabled is not null && enabled.RootElement.TryGetProperty( "Version", out var format ) &&
			(format.ValueKind != JsonValueKind.Number || !format.TryGetInt32( out var version ) || version is < 0 or > 1) )
			throw new InvalidDataException( $"{DefaultDirectory}/enabledmods.json: unsupported manifest version." );

		var folders = Children( fs, $"{DefaultDirectory}/mods" )
			.Concat( Children( fs, $"{DefaultDirectory}/packages" ).SelectMany( p => Children( fs, $"{p}/mods" ) ) );
		var mods = new List<Mod>();
		foreach ( var folder in folders )
		{
			using var manifest = ReadObject( fs, $"{folder}/mod.json" );
			if ( manifest is null ) continue;
			var json = manifest.RootElement;
			if ( !json.TryGetProperty( "Name", out var name ) || name.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace( name.GetString() ) )
				throw new InvalidDataException( $"{folder}/mod.json: expected a nonempty Name." );
			var modVersion = "0.0.0";
			if ( json.TryGetProperty( "Version", out var v ) )
			{
				if ( v.ValueKind != JsonValueKind.String )
					throw new InvalidDataException( $"{folder}/mod.json: expected a string Version." );
				modVersion = v.GetString();
			}
			if ( !IsEnabled( enabled, name.GetString(), modVersion ) ) continue;

			var priority = 0;
			if ( json.TryGetProperty( "LoadPriority", out var rank ) && (rank.ValueKind != JsonValueKind.Number || !rank.TryGetInt32( out priority )) )
				throw new InvalidDataException( $"{folder}/mod.json: expected an integer LoadPriority." );
			mods.Add( new( folder, name.GetString(), priority ) );
		}

		var unique = new List<Mod>();
		foreach ( var group in mods.GroupBy( mod => mod.Name, StringComparer.Ordinal ) )
		{
			if ( group.Count() == 1 ) unique.Add( group.First() );
			else Log.Warning( $"{DefaultDirectory}: multiple enabled mods named '{group.Key}'; ignoring all versions." );
		}
		return new( unique.OrderByDescending( mod => mod.Priority ).ThenBy( mod => mod.Root, StringComparer.Ordinal ).Select( mod => mod.Root ).ToArray() );
	}

	private static bool IsEnabled( JsonDocument enabled, string name, string version )
	{
		if ( enabled is null || !enabled.RootElement.TryGetProperty( name, out var flag ) ) return true;
		if ( flag.ValueKind == JsonValueKind.Object && !flag.TryGetProperty( version, out flag ) ) return true;
		if ( flag.ValueKind is JsonValueKind.True or JsonValueKind.False ) return flag.GetBoolean();
		throw new InvalidDataException( $"enabledmods.json: expected a boolean for '{name}' ({version})." );
	}

	private static IEnumerable<string> Children( BaseFileSystem fs, string root ) => fs.FindDirectory( root )
		.Where( IsSegment ).Select( name => $"{root}/{name}" );

	internal IEnumerable<SourceGameMount.ContentSource> Files( BaseFileSystem fs )
	{
		// Northstar checks loose overrides before reading any VPK, regardless of the VPK owner's priority.
		foreach ( var root in ModRoots )
		{
			var loose = $"{root}/mod";
			if ( fs.DirectoryExists( loose ) ) yield return new( fs, loose, false, Files: fs.FindFile( loose, recursive: true )
				.Where( IsAssetPath ).Order( StringComparer.Ordinal ).Select( file => $"{loose}/{file}" ).ToArray() );
		}

		// Global mod VPKs first so per-map archives never shadow shared overrides, matching retail VPK ordering.
		var mapScoped = new List<string>();
		foreach ( var root in ModRoots )
		{
			var (global, scoped) = ReadArchives( fs, $"{root}/vpk" );
			foreach ( var archive in global )
				yield return new( fs, archive, true, Include: IsAssetPath );
			mapScoped.AddRange( scoped );
		}
		foreach ( var archive in mapScoped )
			yield return new( fs, archive, true, Include: IsAssetPath );
	}

	private static (List<string> Global, List<string> MapScoped) ReadArchives( BaseFileSystem fs, string folder )
	{
		var global = new List<string>();
		var mapScoped = new List<string>();
		using var config = ReadObject( fs, $"{folder}/vpk.json" );
		foreach ( var file in fs.FindFile( folder, $"{VpkPrefix}*{VpkSuffix}" ).Order( StringComparer.Ordinal ) )
		{
			if ( !IsSegment( file ) ) continue;
			var stem = file[VpkPrefix.Length..^VpkSuffix.Length];
			var common = stem.Equals( "client_mp_common", StringComparison.OrdinalIgnoreCase ) || stem.Equals( "client_mp_northstar_common", StringComparison.OrdinalIgnoreCase );
			var isPreload = config is not null && Declares( config, "Preload", file, stem );
			var isMapOnly = config is not null && Declares( config, "MapOnly", file, stem );
			var isGlobal = config is null ? common : isPreload && !isMapOnly;
			(isGlobal ? global : mapScoped).Add( $"{folder}/{file}" );
		}
		return (global, mapScoped);
	}

	private static bool Declares( JsonDocument config, string section, string file, string stem )
	{
		if ( !config.RootElement.TryGetProperty( section, out var values ) ) return false;
		if ( values.ValueKind != JsonValueKind.Object ) throw new InvalidDataException( $"vpk.json: expected an object for {section}." );
		foreach ( var entry in values.EnumerateObject() )
		{
			if ( !entry.Name.Equals( file, StringComparison.OrdinalIgnoreCase ) && !entry.Name.Equals( stem, StringComparison.OrdinalIgnoreCase ) &&
				!entry.Name.Equals( $"{stem}.bsp", StringComparison.OrdinalIgnoreCase ) ) continue;
			return entry.Value.ValueKind == JsonValueKind.True || (section == "MapOnly" && entry.Value.ValueKind == JsonValueKind.String);
		}
		return false;
	}

	private static JsonDocument ReadObject( BaseFileSystem fs, string path )
	{
		if ( !fs.FileExists( path ) ) return null;
		using var stream = fs.OpenRead( path );
		if ( stream.Length > MaxManifestBytes ) throw new InvalidDataException( $"{path}: manifest exceeds {MaxManifestBytes} bytes." );
		try
		{
			var result = JsonDocument.Parse( stream, JsonOptions );
			if ( result.RootElement.ValueKind == JsonValueKind.Object ) return result;
			result.Dispose();
			throw new InvalidDataException( $"{path}: expected a JSON object." );
		}
		catch ( JsonException e ) { throw new InvalidDataException( $"{path}: {e.Message}", e ); }
	}

	private static bool IsSegment( string value ) => value.Length > 0 && !value.EndsWith( '.' ) && !value.EndsWith( ' ' ) &&
		!value.Any( c => char.IsControl( c ) || c is '/' or '\\' or ':' or '<' or '>' or '"' or '|' or '?' or '*' );

	private static bool IsAssetPath( string path )
	{
		if ( !path.Split( '/' ).All( IsSegment ) ) return false;
		return Path.GetExtension( path ).ToLowerInvariant() is ".bsp" or ".bsp_lump" or ".ent" or ".mdl" or ".phy" or ".ani" or ".vtx" or ".vvd"
			or ".vmt" or ".vtf" or ".pcf" or ".wav" or ".txt" or ".dat" or ".lst" or ".res" or ".vcd";
	}
}
