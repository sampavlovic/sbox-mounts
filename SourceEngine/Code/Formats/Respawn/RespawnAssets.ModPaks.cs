using System;
using System.Text.Json;

namespace Source1;

partial class RespawnAssets
{
	// Retail pak indices, including common at slot zero, remain stable for shader sets, UI and the disk cache.
	private readonly List<string> _modPaks = [];

	private string PakPath( int index ) => index < _paks.Count ? _paks[index] : _modPaks[index - _paks.Count];

	private string StarPakPath( int index, string headerPath )
	{
		if ( index < _paks.Count )
			return $"{_gameDirectory}/{headerPath}";

		// Northstar installs the declared stream as a sibling of its RPak, even for a paks/Win64/... header path.
		var name = Path.GetFileName( headerPath );
		if ( !name.EndsWith( ".starpak", StringComparison.OrdinalIgnoreCase ) || name.Contains( ':' ) )
			throw new InvalidDataException( $"{PakPath( index )}: invalid StarPak name '{headerPath}'." );
		var path = PakPath( index );
		return path[..(path.LastIndexOf( '/' ) + 1)] + name;
	}

	private void IndexModPaks( IReadOnlyList<string> modRoots )
	{
		if ( modRoots.Count == 0 ) return;

		var rules = new List<ModPakRule>();
		var aliases = new List<(string Alias, string Target)>();
		foreach ( var root in modRoots )
		{
			var (modRules, modAliases) = ReadModPakRules( root );
			rules.AddRange( modRules );
			aliases.AddRange( modAliases );
		}

		var globalLoaded = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var allLoaded = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var path in _paks )
		{
			var family = PakNamePattern.Match( Path.GetFileName( path ) ).Groups["family"].Value;
			if ( string.IsNullOrEmpty( family ) ) continue;
			var pakName = family + ".rpak";
			allLoaded.Add( pakName );
			if ( family.Equals( "common", StringComparison.OrdinalIgnoreCase ) || family.Equals( "ui", StringComparison.OrdinalIgnoreCase ) )
				globalLoaded.Add( pakName );
		}

		var requested = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var globalActive = ResolveModPaks( rules, globalLoaded, requested, aliases: [], includeMapScoped: false );
		allLoaded.UnionWith( globalLoaded );
		var mapActive = ResolveModPaks( rules, allLoaded, requested, aliases, includeMapScoped: true );

		// Index global mod RPaks before map-scoped ones so per-map overrides never shadow shared mod assets.
		foreach ( var rule in rules.Where( r => globalActive.Contains( r.Path ) )
			.Concat( rules.Where( r => mapActive.Contains( r.Path ) ) ) )
		{
			var index = _paks.Count + _modPaks.Count;
			RPakFile pak;
			try { pak = new RPakFile( _fileSystem, rule.Path ); }
			catch ( Exception e ) when ( IsPakReadError( e ) )
			{
				throw new InvalidDataException( $"{rule.Path}: could not index Northstar RPak: {e.Message}", e );
			}
			_modPaks.Add( rule.Path );
			foreach ( var asset in pak.Assets )
			{
				if ( asset.Type == Matl || asset.Type == Txtr )
					_assets.TryAdd( asset.Guid, (index, asset) );
			}
		}
	}

	private HashSet<string> ResolveModPaks(
		IReadOnlyList<ModPakRule> rules,
		HashSet<string> loaded,
		HashSet<string> requested,
		IReadOnlyList<(string Alias, string Target)> aliases,
		bool includeMapScoped )
	{
		var active = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		bool changed;
		do
		{
			changed = false;
			foreach ( var (alias, target) in aliases )
			{
				if ( loaded.Contains( target ) && loaded.Add( alias ) )
					changed = true;
			}
			foreach ( var rule in rules )
			{
				var triggered = rule.Preload
					|| (includeMapScoped && rule.MapScoped)
					|| (rule.After is not null && loaded.Contains( rule.After ));
				if ( !triggered || !requested.Add( rule.Path ) ) continue;
				if ( !_fileSystem.FileExists( rule.Path ) )
				{
					Log.Warning( $"Northstar RPak declared but missing: {rule.Path}" );
					continue;
				}
				active.Add( rule.Path );
				loaded.Add( Path.GetFileName( rule.Path ) );
				changed = true;
			}
		} while ( changed );
		return active;
	}

	private static bool IsPakReadError( Exception e ) => e is IOException or InvalidDataException or ArgumentOutOfRangeException or IndexOutOfRangeException or NotSupportedException;

	private readonly record struct ModPakRule( string Path, bool Preload, bool MapScoped, string After );

	private static void ValidatePakFilename( string manifest, string name )
	{
		if ( name.IndexOfAny( ['/', '\\', ':'] ) >= 0 || !name.EndsWith( ".rpak", StringComparison.OrdinalIgnoreCase ) )
			throw new InvalidDataException( $"{manifest}: invalid RPak filename '{name}'." );
	}

	private (ModPakRule[] Rules, (string Alias, string Target)[] Aliases) ReadModPakRules( string root )
	{
		var directory = $"{root}/paks";
		var manifest = $"{directory}/rpak.json";
		if ( !_fileSystem.FileExists( manifest ) ) return ([], []);

		using var stream = _fileSystem.OpenRead( manifest );
		try
		{
			using var document = JsonDocument.Parse( stream, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip } );
			var rules = new Dictionary<string, ModPakRule>( StringComparer.OrdinalIgnoreCase );
			var aliases = new List<(string Alias, string Target)>();
			foreach ( var section in document.RootElement.EnumerateObject() )
			{
				if ( section.Name is "Preload" or "Postload" )
				{
					foreach ( var item in section.Value.EnumerateObject() )
					{
						var name = item.Name;
						ValidatePakFilename( manifest, name );
						var rule = rules.GetValueOrDefault( name, new ModPakRule( $"{directory}/{name}", false, false, null ) );
						rules[name] = section.Name == "Preload"
							? rule with { Preload = item.Value.GetBoolean() }
							: rule with { After = item.Value.GetString() };
					}
				}
				else if ( section.Name == "Aliases" )
				{
					foreach ( var item in section.Value.EnumerateObject() )
					{
						ValidatePakFilename( manifest, item.Name );
						var target = item.Value.GetString();
						ValidatePakFilename( manifest, target ?? "" );
						aliases.Add( (item.Name, target) );
					}
				}
				else if ( section.Name.EndsWith( ".rpak", StringComparison.OrdinalIgnoreCase ) )
				{
					// Top-level "<pak>.rpak": "<map regex>" rules bind custom map RPaks to map names.
					ValidatePakFilename( manifest, section.Name );
					var pattern = section.Value.GetString();
					if ( string.IsNullOrWhiteSpace( pattern ) )
						throw new InvalidDataException( $"{manifest}: expected a map regex string for '{section.Name}'." );
					var rule = rules.GetValueOrDefault( section.Name, new ModPakRule( $"{directory}/{section.Name}", false, false, null ) );
					rules[section.Name] = rule with { MapScoped = true };
				}
			}
			var ordered = rules.Values
				.OrderBy( r => r.Path.EndsWith( "_loadscreen.rpak", StringComparison.OrdinalIgnoreCase ) )
				.ThenBy( r => r.Path, StringComparer.OrdinalIgnoreCase )
				.ToArray();
			return (ordered, aliases.ToArray());
		}
		catch ( Exception e ) when ( e is JsonException or InvalidOperationException )
		{
			throw new InvalidDataException( $"{manifest}: invalid Northstar RPak rules: {e.Message}", e );
		}
	}
}
