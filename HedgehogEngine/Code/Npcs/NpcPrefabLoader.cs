using Sandbox.Mounting;
using Sandbox.Npcs.Layers;
using System;

namespace HedgehogEngine;

/// <summary>A spawnable character: where its model lives, the brain it gets, and what it bursts into.</summary>
internal sealed record NpcDefinition( string Name, string Title, string Archive, string Model,
	float Health, float Sight, string Preview, string Sounds, bool Flying = false, bool Character = false, string[] Pieces = null )
{
	// Sound banks are the modern (52*) sets; 51* are Classic's.
	// A property, not a static field: hotload keeps static values, so a field would hold the table from before an edit.
	public static NpcDefinition[] All =>
	[
		new( "sonic", "Sonic", "Sonic", "chr_Sonic_HD", 1, 21.1f, "sn_idle_loop", "Sonic/22PLY_SNC_PAM.csb", Character: true ),
		new( "classicsonic", "Classic Sonic", "SonicClassic", "chr_classic_sonic_HD", 1, 21.1f, "sc_idle_loop", "SonicClassic/21PLY_SNC_PAM.csb", Character: true ),
		new( "tails", "Tails", "tails", "chr_tails_HD", 1, 21.1f, "tl_idle_loop", null, Character: true ),
		new( "shadow", "Shadow", "bsd", "chr_Shadow_HD", 1, 30, "sh_idle_loop", "bsd/52BOS_BSD.csb", Character: true ),
		new( "motobug", "Moto Bug", "EnemyMotora", "enm_motora_HD", 20, 30, "mtr_idle_loop", "EnemyMotora/52ENM_MTR.csb",
			Pieces: [.. Enumerable.Range( 1, 5 ).Select( i => $"EnemyMotora/enm_motora_brk_{i:000}" )] ),
		new( "spinner", "Spinner", "EnemySpinner", "enm_spina_HD", 20, 20, "spn_idle_loop", "EnemySpinner/52ENM_SPN.csb", Flying: true,
			Pieces: [.. Enumerable.Range( 1, 5 ).Select( i => $"EnemySpinner/enm_spina_brk{i:000}" )] ),
		new( "eggpawn", "Egg Pawn", "EnemyEPawnCommon", "enm_eggpawn_HD", 30, 30, "eppla_idle_loop", "EnemyEPawnCommon/52ENM_EPN.csb",
			Pieces: [.. Enumerable.Range( 1, 6 ).Select( i => $"EnemyEPawnPLA/enm_eggpawn_brk_{i:000}" )] ),
		new( "gunhunter", "Gun Hunter", "EnemyGunHunter", "enm_gunhunter_HD", 30, 25, "ght_idle_loop", "EnemyGunHunter/52ENM_GHT.csb",
			Pieces: [.. Enumerable.Range( 1, 5 ).Select( i => $"EnemyGunHunter/enm_gunhunter_brk_{i:000}" )] ),
		new( "crabmeat", "Crabmeat", "EnemyGanigani", "enm_ganigani_HD", 30, 25, "gan_idle_loop", "EnemyGanigani/52ENM_GAN.csb",
			Pieces: [.. Enumerable.Range( 1, 5 ).Select( i => $"EnemyGanigani/enm_ganigani_brk_{i:000}" )] ),
		new( "gunbeetle", "Gun Beetle", "EnemyBeetle", "enm_gunbeetle_HD", 20, 15, "btl_gun_idle_loop", "EnemyBeetle/52ENM_BTL.csb", Flying: true,
			Pieces: [.. Enumerable.Range( 1, 5 ).Select( i => $"EnemyBeetle/enm_beetle_brk_{i:000}" )] ),
		new( "lander", "Lander", "EnemyLander", "enm_lander_HD", 20, 15, "lan_idle_loop", "EnemyLander/52ENM_LAN.csb",
			Pieces: [.. Enumerable.Range( 1, 5 ).Select( i => $"EnemyLander/enm_lander_brk_{i:000}" )] ),
		new( "aerocannon", "Aero Cannon", "EnemyAeroCannon", "enm_aerocannon_HD", 20, 20, "acn_idle_air_loop", "EnemyAeroCannon/52ENM_CAN.csb", Flying: true,
			Pieces: [.. Enumerable.Range( 1, 5 ).Select( i => $"EnemyAeroCannon/cmn_aerocannon_brk_{i:000}" )] ),
	];

	/// <summary>Adds a prefab for every character whose model this install has.</summary>
	public static void Mount( GenerationsMount host, MountContext context )
	{
		foreach ( var npc in All )
		{
			if ( host.FindArchive( npc.Archive )?.Names.Contains( npc.Model + ".model" ) != true ) continue;
			var loader = new NpcPrefabLoader( npc );
			loader.Tags.Add( "npc" );
			context.Add( ResourceType.PrefabFile, $"entities/npcs/{npc.Name}.prefab", loader );
		}
	}
}

/// <summary>
/// Builds a character's prefab: its model playing raw clips, a hull sized from the model, navigation (or flight),
/// senses, and its brain.
/// </summary>
internal sealed class NpcPrefabLoader( NpcDefinition definition ) : ResourceLoader<GenerationsMount>
{
	PrefabFile prefab;

	protected override object Load()
	{
		string Mounted( string path ) => $"mount://{Host.Ident}/{path}.vmdl";
		var modelPath = Mounted( $"{definition.Archive}/{definition.Model}" );
		var builder = new PrefabBuilder().WithName( Path )
			.WithMetadata( "Title", definition.Title )
			.WithMetadata( "Group", Host.Title )
			.WithMetadata( "PreviewModel", modelPath )
			.WithMetadata( "PreviewSequence", definition.Preview );

		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			var root = new GameObject( true, definition.Title );
			root.Tags.Add( "npc" );
			root.NetworkMode = NetworkMode.Object;

			var model = Model.Load( modelPath );
			var visuals = new GameObject( root, true, "model" );
			var renderer = visuals.AddComponent<SkinnedModelRenderer>();
			renderer.Model = model;
			renderer.UseAnimGraph = false;
			renderer.CreateBoneObjects = true; // effects ride the models' Effect_* bones
			renderer.Sequence.Name = definition.Preview;
			if ( definition.Character ) visuals.AddComponent<HedgehogCharacter>().Renderer = renderer;

			// Hull from the model's bind pose: badniks hover or sit low, so it starts at the feet either way.
			var bounds = model.Bounds;
			float height = MathF.Max( bounds.Maxs.z, 16 ), radius = MathF.Max( MathF.Max( bounds.Size.x, bounds.Size.y ) * 0.35f, 8 );
			// Not tagged playercontroller: the sandbox's bullet traces skip that tag and look for hitboxes, which these
			// models don't have, so the hull itself is what weapons hit.
			var hull = new GameObject( root, true, "collider" );
			var collider = hull.AddComponent<BoxCollider>();
			collider.Center = Vector3.Up * (height * 0.5f);
			collider.Scale = new Vector3( radius * 2, radius * 2, height );
			var body = root.AddComponent<Rigidbody>();
			body.MotionEnabled = false;
			body.EnableImpactDamage = false;
			body.Locking = new PhysicsLock { Pitch = true, Roll = true };
			body.Gravity = !definition.Flying;

			if ( definition.Flying )
			{
				var flight = root.AddComponent<FlyingLayer>();
				flight.HoverHeight = 1.5f * ModelLoader.Scale;
			}
			else
			{
				var agent = root.AddComponent<NavMeshAgent>();
				agent.Radius = radius;
				agent.Height = height;
				agent.Acceleration = 4000;
				root.AddComponent<NavigationLayer>();
			}

			var senses = root.AddComponent<SensesLayer>();
			senses.SightRange = definition.Sight * ModelLoader.Scale;
			senses.HearingRange = 10 * ModelLoader.Scale;
			var animation = root.AddComponent<AnimationLayer>();
			animation.EnableFootstepSounds = false;

			// A switch, not a lambda per definition: hotload can't patch lambdas held in a static table.
			HedgehogNpc npc = definition.Name switch
			{
				"sonic" => root.AddComponent<SonicNpc>(),
				"shadow" => root.AddComponent<ShadowNpc>(),
				"classicsonic" => root.AddComponent<ClassicSonicNpc>(),
				"tails" => root.AddComponent<TailsNpc>(),
				"motobug" => root.AddComponent<MotoBug>(),
				"spinner" => root.AddComponent<Spinner>(),
				"eggpawn" => root.AddComponent<EggPawn>(),
				"gunhunter" => root.AddComponent<GunHunter>(),
				"crabmeat" => root.AddComponent<Crabmeat>(),
				"gunbeetle" => root.AddComponent<GunBeetle>(),
				"lander" => root.AddComponent<Lander>(),
				"aerocannon" => root.AddComponent<AeroCannon>(),
				_ => throw new InvalidOperationException( $"No brain for {definition.Name}." ),
			};
			npc.Renderer = renderer;
			npc.Animation = animation;
			npc.DisplayName = definition.Title;
			npc.Health = definition.Health;
			npc.EyeHeight = height * 0.8f;
			npc.SoundBank = definition.Sounds;
			npc.EffectArchive = definition.Archive;
			if ( definition.Pieces is not null ) npc.BreakPieces = [.. definition.Pieces.Select( Mounted )];
		}

		return prefab = builder.Create();
	}

	protected override void Shutdown()
	{
		PrefabBuilder.Destroy( prefab );
		prefab = null;
		base.Shutdown();
	}
}
