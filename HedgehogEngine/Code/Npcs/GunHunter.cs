using Sandbox.Npcs;
using System;

namespace HedgehogEngine;

/// <summary>
/// Gun Hunter (EnemyGunHunter): stands its ground, turns to find its target (EnableTurnSearch), takes aim for
/// ShotReadyTime with its charge glow, fires, and waits ShotInterval before the next shot. Defaults are its City
/// Escape set data; shots fly at Enemy.prm's ShotSpeedMini plus part of ShotSpeedOffset.
/// </summary>
[Title( "Gun Hunter" ), Category( "Sonic Generations" ), Icon( "gps_fixed" )]
public sealed class GunHunter : HedgehogNpc
{
	[Property] public float AttackRange { get; set; } = 20f;    // m: fires within this (the 2D lanes' 5 m is for side-on play)
	[Property] public float ShotReadyTime { get; set; } = 1f;
	[Property] public float ShotInterval { get; set; } = 2f;
	[Property] public float ShotSpeed { get; set; } = 18f;      // m/s: ShotSpeedMini 8 + ShotSpeedOffset 20 / 2. ponytail: the offset's scaling isn't known
	[Property] public float Damage { get; set; } = 10f;

	enum State { Idle, Seek, Turn, Ready, Shoot, Cooldown }
	State state;
	GameObject target;
	TimeSince inState;

	protected override string DefaultSoundBank => "EnemyGunHunter/52ENM_GHT.csb";
	protected override string DefaultEffectArchive => "EnemyGunHunter";
	protected override (string Clip, float From)[] Gaits { get; } = [("ght_idle_loop", 0)];
	// Its servos while it steps round.
	protected override string LoopCue => ActionClip?.StartsWith( "ght_turn" ) == true ? "5122_walk" : null;

	protected override void OnStart()
	{
		Faction = Factions.Enemy;
		EffectScale = 0.5f; // the enemy base spawns effects at half its scale (seen in the Moto Bug's code, same base field)
		base.OnStart();
		HoldHere( "ef_en_ght_yh2_eye_light", true, bone: "Effect_Scensor1" );
	}

	Vector3 Muzzle() => Renderer.IsValid() && Renderer.TryGetBoneTransform( "Effect_Muzzle", out var bone ) ? bone.Position : GameObject.GetBounds().Center;

	void Enter( State next, string clip )
	{
		state = next;
		inState = 0;
		Act( clip );
	}

	protected override void Think()
	{
		switch ( state )
		{
			case State.Idle:
				target = Target( Senses?.SightRange ?? 1000 );
				if ( target is null ) break;
				Enter( State.Seek, "ght_seek" );
				break;

			case State.Seek:
				if ( ActionDone ) Enter( State.Turn, null );
				break;

			case State.Turn:
				target = Target( Senses?.SightRange ?? 1000 );
				if ( target is null )
				{
					Enter( State.Idle, null );
					break;
				}
				// Big turns play its turning steps, small ones it just squares up.
				var to = (target.WorldPosition - WorldPosition).WithZ( 0 ).Normal;
				float side = Vector3.Dot( to, WorldRotation.Left ), front = Vector3.Dot( to, WorldRotation.Forward );
				if ( front < 0.7f && ActionClip is null ) Act( front < -0.5f ? "ght_turn_180" : side > 0 ? "ght_turn_l" : "ght_turn_r" );
				Face( target.WorldPosition, 150 );
				if ( ActionClip is not null && !ActionDone ) break;
				Act( null );
				if ( front < 0.95f || target.WorldPosition.Distance( WorldPosition ) > AttackRange * M ) break;
				Enter( State.Ready, "ght_shot_ready_s" );
				Cue( "5122_charge" );
				Hold( "ef_en_ght_yh2_shot_omen", true, bone: "Effect_Muzzle" );
				break;

			case State.Ready:
				if ( target.IsValid() ) Face( target.WorldPosition, 90 );
				if ( ActionClip == "ght_shot_ready_s" && ActionDone ) Act( "ght_shot_ready_loop" );
				if ( inState < ShotReadyTime ) break;
				Hold( "ef_en_ght_yh2_shot_omen", false, bone: "Effect_Muzzle" );
				Enter( State.Shoot, "ght_shot" );
				Fire();
				break;

			case State.Shoot:
				if ( !ActionDone ) break;
				Enter( State.Cooldown, "ght_shot_e" );
				break;

			case State.Cooldown:
				if ( ActionDone && ActionClip is not null ) Act( null );
				if ( inState >= ShotInterval ) Enter( State.Turn, null );
				break;
		}
	}

	void Fire()
	{
		var muzzle = Muzzle();
		Effect( "ef_en_ght_yh2_muzzle", attach: true, bone: "Effect_Muzzle" );
		Cue( "5122_shot" );
		var aim = target.IsValid() ? (Center( target ) - muzzle).Normal : WorldRotation.Forward;
		var bullet = new GameObject( true, "gun hunter shot" ) { WorldPosition = muzzle, WorldRotation = Rotation.LookAt( aim ) };
		var shot = bullet.AddComponent<HedgehogBullet>();
		shot.Velocity = aim * ShotSpeed * M;
		shot.Damage = Damage;
		shot.Shooter = GameObject;
		bullet.NetworkSpawn();
	}

	protected override void OnDamaged( IDamageable.DamageEvent e )
	{
		if ( Health <= 0 ) return;
		Hold( "ef_en_ght_yh2_shot_omen", false, bone: "Effect_Muzzle" );
		var from = e.DamageInfo.Origin - WorldPosition;
		Enter( State.Cooldown, Vector3.Dot( from, WorldRotation.Forward ) >= 0 ? "ght_damage_f" : "ght_damage_b" );
	}
}

/// <summary>A badnik's shot: flies straight with the game's tracer, hurts what it hits, bursts with its impact.</summary>
public sealed class HedgehogBullet : Component
{
	[Property, Sync] public Vector3 Velocity { get; set; }
	[Property] public float Damage { get; set; } = 10;
	[Property] public GameObject Shooter { get; set; }
	[Property] public float Lifetime { get; set; } = 4;
	/// <summary>Pull on the shot, inches/s² (the Lander's lobbed balls fall; bullets don't).</summary>
	[Property] public Vector3 Acceleration { get; set; }
	/// <summary>Its tracer effects (archive/name, comma-separated) and, for shots that have one, a model.</summary>
	[Property, Sync] public string Tracer { get; set; } = "EnemyGunHunter/ef_en_bee_yh1_bullet";
	[Property, Sync] public string ModelPath { get; set; }
	/// <summary>What it bursts into (archive/name) and the cue it makes (bank|cue).</summary>
	[Property] public string ImpactEffect { get; set; } = "EnemyCommon/ef_en_com_yh1_bullet_impact";
	[Property] public string ImpactCue { get; set; } = "EnemyCommon/52ENM_CMN.csb|5002_bullet";
	TimeSince alive;

	protected override void OnStart()
	{
		alive = 0;
		foreach ( var tracer in Tracer?.Split( ',' ) ?? [] )
			if ( tracer.Split( '/', 2 ) is [var archive, var effect] ) Effects.Spawn( archive, effect, GameObject, false );
		if ( ModelPath is not null ) new GameObject( GameObject, true, "shot" ).AddComponent<ModelRenderer>().Model = Model.Load( ModelPath );
	}

	protected override void OnFixedUpdate()
	{
		if ( IsProxy ) return;
		var from = WorldPosition;
		if ( Acceleration != Vector3.Zero ) Velocity += Acceleration * Time.Delta;
		var to = from + Velocity * Time.Delta;
		var hit = Scene.Trace.Ray( from, to ).Radius( 6 ).IgnoreGameObjectHierarchy( Shooter ).WithoutTags( "debris", "trigger" ).Run();
		if ( hit.Hit )
		{
			if ( hit.GameObject?.GetComponentInParent<Component.IDamageable>() is { } victim )
			{
				var info = new DamageInfo( Damage, Shooter, GameObject ) { Position = hit.HitPosition, Origin = from };
				info.Tags.Add( "bullet" );
				victim.OnDamage( info );
			}
			Impact( hit.HitPosition, ImpactEffect, ImpactCue );
			GameObject.Destroy();
			return;
		}
		WorldPosition = to;
		if ( alive > Lifetime ) GameObject.Destroy();
	}

	[Rpc.Broadcast]
	static void Impact( Vector3 position, string effect, string cue )
	{
		var go = new GameObject( true, "impact" ) { WorldPosition = position };
		var (root, seconds) = effect?.Split( '/', 2 ) is [var archive, var name] ? Effects.Spawn( archive, name, go, true ) : (null, 0);
		go.AddComponent<TimedDestroy>().Seconds = root is null ? 0 : seconds;
		if ( cue?.Split( '|', 2 ) is [var bank, var sound] ) Audio.Play( bank, sound, position );
	}
}
