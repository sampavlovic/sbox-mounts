using System;

namespace Source1.R2;

/// <summary>
/// Titanfall 2. Its content is in Respawn's LZHAM-compressed VPKs (vpk/english*_dir.vpk), models are MDL v53 with
/// their geometry embedded, and materials and textures live in the RPaks (r2/paks/Win64), indexed on first use.
/// </summary>
public sealed class Mount : SourceGameMount
{
	protected override string ContentDirectory => "r2";
	public override string Ident => "r2";
	public override string Title => "Titanfall 2";
	public override long AppId => 1237970;

	private protected override bool IsRespawn => true;

	/// <summary>
	/// Titanfall 2's single-player NPC voice, the prefix being the speaker's voice and set. Grunts speak the battle chatter
	/// diag_{imc|mcor}_grunt{n}_bc_{category}_NN (the campaign's grunt_chatter lines; their _gs_ aliases are empty stubs),
	/// spectres diag_imc_spectre_gs_{category}_NN_T, whose names end in a number and a take, so numbered lines are listed
	/// too. Prowlers cry prowler_vocal_*.
	/// </summary>
	protected internal override string[] VoicePatterns( string prefix, VoiceLine line ) => line switch
	{
		VoiceLine.Alert => Chatter( "spotenemypilot", "engagepilotenemy", "transidletocombatinit" ),
		VoiceLine.AlertNpc => Chatter( "engageenemygrunt", "spotenemygrunt", "engagingspectre", "engagingstalker", "engagingprowler" ),
		VoiceLine.Kill => Chatter( "killenemypilot", "killenemygrunt", "killenemyspectre" ),
		VoiceLine.Grenade => Chatter( "grenadeoutcall", "grenadeout" ),
		VoiceLine.Death => Chatter( "death", "spectredeath" ),
		VoiceLine.Pain => ["{0}_pain_small", "{0}_pain_large"],
		VoiceLine.Idle => ["{0}_growl_idle"],
		_ => [],
	};

	static string[] Chatter( params string[] categories ) => categories
		.SelectMany( category => Enumerable.Range( 1, 15 ).Select( i => $"{{0}}_{category}_{i:00}" ).Prepend( $"{{0}}_{category}" ) ).ToArray();

	private static readonly Dictionary<string, ResourceFactory> R2Types = new( StringComparer.OrdinalIgnoreCase )
	{
		{ ".bsp", new( ResourceType.Scene, static path => new RespawnMapLoader( path ) ) },
		{ ".mdl", FileTypes[".mdl"] },
		{ ".vmt", FileTypes[".vmt"] },
		{ ".vtf", FileTypes[".vtf"] },
		{ ".wav", FileTypes[".wav"] },
	};

	private protected override IReadOnlyDictionary<string, ResourceFactory> ResourceTypes => R2Types;

	/// <summary>
	/// The pilot guns (mp_weapon_*) and the titans' (mp_titanweapon_*); abilities and cores aren't held. Scripts that only
	/// #base another (the XO-16 shorty) aren't read: their user takes the base's stats.
	/// </summary>
	protected override string WeaponScriptPrefix => "scripts/weapons/mp_";

	private protected override SourceModelWeaponData ReadWeaponScript( VmtNode root, string path, SkillConfig skill )
	{
		var file = System.IO.Path.GetFileName( path );
		if ( !file.StartsWith( "mp_weapon_", StringComparison.OrdinalIgnoreCase ) && !file.StartsWith( "mp_titanweapon_", StringComparison.OrdinalIgnoreCase ) )
			return null;
		var data = WeaponScriptData.Read( root, path );
		if ( data.PrimaryAmmo is { } ammo ) _stockpiles[ammo] = data.StockpileMax;
		return data;
	}

	/// <summary>Each pilot gun's stockpile is its own ammo type, named after its script, holding up to its ammo_stockpile_max.</summary>
	readonly System.Collections.Generic.Dictionary<string, int> _stockpiles = new( StringComparer.OrdinalIgnoreCase );

	private protected override (string Title, int? Capacity) AmmoDefaults( string ammo ) =>
		(Weapons.TitleOf( ammo ) ?? ammo, _stockpiles.TryGetValue( ammo, out var max ) ? max : null);

	/// <summary>The script's hud_icon (SP_BASE over the root), an image in the ui RPaks' atlases, as <c>&lt;script&gt;.icon.vtex</c>.</summary>
	private protected override string MountScriptIcon( MountContext context, string script, VmtNode root )
	{
		static string Usable( string value ) => string.IsNullOrWhiteSpace( value ) || value.Equals( "<KEEP_DEFAULT>", StringComparison.OrdinalIgnoreCase ) ? null : value;
		var sp = root.Children.FirstOrDefault( x => x.IsBlock && x.Name.Equals( "SP_BASE", StringComparison.OrdinalIgnoreCase ) );
		if ( (Usable( sp?.Values.GetValueOrDefault( "hud_icon" ) ) ?? Usable( root.Values.GetValueOrDefault( "hud_icon" ) )) is not { } icon )
			return null;
		var path = $"{script}.icon.vtex";
		context.Add( ResourceType.Texture, path, new RespawnUiImageLoader( icon ) );
		return $"mount://{Ident}/{path}";
	}

	/// <summary>A "#TOKEN" from the game's English strings (resource/r1_english.txt, UTF-16 "key" "value" pairs); other text as is.</summary>
	internal static string Localize( string text )
	{
		if ( string.IsNullOrEmpty( text ) || text[0] != '#' ) return text ?? "";
		var english = _english;
		if ( english is null )
		{
			english = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
			if ( Sandbox.Mounting.Directory.Get( "r2" ) is SourceGameMount mount && mount.TryOpenContentFile( "resource/r1_english.txt", out var stream ) )
			{
				using var reader = new StreamReader( stream, System.Text.Encoding.Unicode, true );
				foreach ( System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches( reader.ReadToEnd(), "\"([^\"]+)\"\\s+\"([^\"]*)\"" ) )
					english.TryAdd( m.Groups[1].Value, m.Groups[2].Value );
				// Kept once read: the map picker can ask for titles before the mount's files are indexed.
				_english = english;
			}
		}
		return english.TryGetValue( text[1..], out var value ) ? value : text;
	}
	static Dictionary<string, string> _english;

	private Lazy<MilesBank> miles = new( () => null );

	/// <summary>The Miles sound bank (r2/sound), read when the mount registers its sounds.</summary>
	internal MilesBank Miles => miles.Value;

	/// <summary>Every Miles event under its own name, and each weapon's sounds under its script class and role.</summary>
	private protected override void MountGameSounds( MountContext context, IEnumerable<SourceModelWeaponData> weapons )
	{
		MilesBank bank;
		try
		{
			bank = Miles;
		}
		catch ( Exception e ) when ( e is IOException or InvalidDataException )
		{
			context.AddError( $"Titanfall 2 sounds were not mounted: {e.Message}" );
			return;
		}
		if ( bank is null ) return;
		static string Path( string name ) => $"sounds/events/{Uri.EscapeDataString( name.ToLowerInvariant() )}.sound";
		foreach ( var name in bank.Events )
			context.Add( ResourceType.GameResource, Path( name ), new MilesSoundLoader( [name], MilesSounds.IsWorld( name ) ) );
		foreach ( var weapon in weapons.OfType<WeaponScriptData>() )
			foreach ( var (role, events) in weapon.SoundEvents )
				context.Add( ResourceType.GameResource, Path( $"{weapon.ClassName}.{role}" ), new MilesSoundLoader( events, role.EndsWith( "_npc" ) ) );
	}

	/// <summary>Titanfall's impact tables (scripts/impacts) in place of Source's surface impacts.</summary>
	internal override bool PlayImpact( in BaseCombatWeapon.ShotEffect shot, string table, bool attacker ) => ImpactTables.Play( this, shot, table, attacker );

	/// <summary>Every surface's impact is the default impact table's, whatever weapon strikes it.</summary>
	private protected override string MountSurfaceImpact( MountContext context, string surface )
	{
		var path = $"{surface[..^".surface".Length]}_impact.prefab";
		context.Add( ResourceType.PrefabFile, path, new ImpactTableLoader( $"mount://{Ident}/{surface}" ) );
		return path;
	}

	/// <summary>The gun script's muzzle flash systems (see <see cref="Firearm"/>), never HL2's.</summary>
	internal override bool DrawMuzzleFlash( string type, GameObject attachment, bool firstPerson, float scale ) => Firearm.MuzzleFlash( attachment, firstPerson );

	/// <summary>Viewmodel clips call shell_eject where the gun throws its shell.</summary>
	internal override ShellEjection ReadBrassEvent( SourceModelSequenceData.Event e ) =>
		e.Name == "AE_CL_VSCRIPT_CALLBACK" && e.Options == "shell_eject" ? Firearm.ShellEvent : null;

	private Lazy<RespawnAssets> assets = new( () => null );

	/// <summary>RPak materials and textures, indexed on first use.</summary>
	internal RespawnAssets Assets => assets.Value;

	/// <summary>The VPKs' "Basic" VMTs (vista grids and light beams) are a texture, additive or not, drawn unlit.</summary>
	internal override string ResolveShader( string shader ) => shader == "basic" ? "unlitgeneric" : shader;

	internal override Material LoadExternalMaterial( string name )
	{
		var path = $"source1/{Ident}/materials/{RespawnAssets.NormalizeName( name )}.vmat";
		// The guns' ammo counter screens (ammo_counter_screen_bg) aren't in the paks, and their VPK VMT is a stale "Basic" one:
		// a black screen of roughness 0.1, which AmmoCounter draws on.
		return Assets?.LoadMaterial( name, path )
			?? (name.Contains( "_screen_bg", StringComparison.OrdinalIgnoreCase ) ? Assets?.SolidMaterial( path, 0, gloss: 0.9f ) : null)
			?? Assets?.LoadLayeredMaterial( name, path, file => TryOpenContentFile( file, out var stream ) ? stream : null );
	}

	/// <summary>A model's materials are built on the main thread: the paks they're in are decompressed while it's read instead.</summary>
	internal override void PrepareMaterials( MdlFile mdl )
	{
		if ( Assets is not { } assets )
			return;
		for ( var i = 0; i < mdl.NumTextures; i++ )
		{
			try { assets.Warm( mdl.GetMaterialName( i ) ); }
			catch ( Exception e ) when ( e is IOException or InvalidDataException or NotSupportedException ) { }
		}
	}

	private protected override IEnumerable<ContentSource> FindContent( InitializeContext context ) =>
		context.GetFileSystem( AppId ) is { } fs ? FindContent( fs ) : null;

	/// <summary>
	/// Decompresses common, which every map and model needs, a few seconds in the background. The editor mounts before its
	/// project's data folder, which holds the pak index, exists, so this waits for it (ponytail: up to 30 s, then goes on without).
	/// </summary>
	private static Task WarmCommon( Lazy<RespawnAssets> assets ) => GameTask.RunInThreadAsync( async () =>
	{
		for ( var i = 0; i < 300 && FileSystem.Data is null; i++ )
			await Task.Delay( 100 );
		assets.Value?.Warm( [] );
	} );

	internal IEnumerable<ContentSource> FindContent( BaseFileSystem fs )
	{
		assets = new Lazy<RespawnAssets>( () => new RespawnAssets( fs, "r2" ) );
		_ = WarmCommon( assets );
		miles = new Lazy<MilesBank>( () => MilesBank.Open( fs, "r2/sound" ) );
		if ( !fs.DirectoryExists( "vpk" ) )
			return [];
		// Shared content first so per-map packs never shadow it.
		return fs.FindFile( "vpk", "english*_dir.vpk" )
			.OrderBy( name => !name.Contains( "mp_common", StringComparison.OrdinalIgnoreCase ) )
			.ThenBy( name => name, StringComparer.OrdinalIgnoreCase )
			.Select( name => new ContentSource( fs, $"vpk/{name}", true ) )
			.ToArray();
	}
}
