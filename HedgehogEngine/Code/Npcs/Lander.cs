using Sandbox.Npcs;
using System;

namespace HedgehogEngine;

/// <summary>
/// Lander (EnemyLander): a legged turret. It sits until a target comes within AttackRad, turns to it, readies a shot
/// in its mouth and lobs a ball up at ShotAngle that falls on the target. Defaults are EnemyLander3D set data (Chemical Plant).
/// </summary>
[Title( "Lander" ), Category( "Sonic Generations" ), Icon( "pest_control" )]
public sealed class Lander : HedgehogNpc
{
	[Property] public float AttackRad { get; set; } = 10f;      // m: it reacts within this
	[Property] public float ShotReadyTime { get; set; } = 1f;
	[Property] public float ShotInterval { get; set; } = 2f;
	[Property] public float ShotSpeed { get; set; } = 2f;       // m/s: only for targets too steep to lob onto
	[Property] public float ShotRange { get; set; } = 5f;       // m: where it lobs with nothing to aim at
	[Property] public float ShotAngle { get; set; } = 45f;      // degrees above the horizontal it lobs at

	enum State { Idle, Turn, Ready, Shoot, Cooldown }
	State state;
	GameObject target;
	TimeSince inState;

	protected override string DefaultSoundBank => "EnemyLander/52ENM_LAN.csb";
	protected override string DefaultEffectArchive => "EnemyLander";
	protected override (string Clip, float From)[] Gaits { get; } = [("lan_idle_loop", 0), ("lan_move_loop", 0.1f)];
	protected override string LoopCue => Speed > 0.1f || state == State.Turn ? "5092_move" : null;

	protected override void OnStart()
	{
		Faction = Factions.Enemy;
		EffectScale = 0.5f; // the enemy base spawns effects at half its scale (seen in the Moto Bug's code, same base field)
		base.OnStart();
	}

	void Enter( State next, string clip )
	{
		state = next;
		inState = 0;
		Act( clip );
	}

	protected override void Think()
	{
		Movement?.Stop(); // IsMove is false in every placement: it stays where it's put
		switch ( state )
		{
			case State.Idle:
				target = Target( AttackRad * M );
				if ( target is null ) break;
				Cue( "5092_seek" );
				Enter( State.Turn, null );
				break;

			case State.Turn:
				if ( !target.IsValid() || !IsLiveTarget( target ) ) { Enter( State.Idle, null ); break; }
				Face( target.WorldPosition, 120 );
				if ( Vector3.Dot( (target.WorldPosition - WorldPosition).WithZ( 0 ).Normal, WorldRotation.Forward ) < 0.97f ) break;
				Enter( State.Ready, "lan_shot_ready_s" );
				Cue( "5092_charge" );
				break;

			case State.Ready:
				if ( target.IsValid() ) Face( target.WorldPosition, 60 );
				if ( ActionClip == "lan_shot_ready_s" && ActionDone ) Act( "lan_shot_ready_loop" );
				if ( inState < ShotReadyTime ) break;
				Enter( State.Shoot, "lan_shot" );
				Fire();
				break;

			case State.Shoot:
				if ( ActionDone ) Enter( State.Cooldown, null );
				break;

			case State.Cooldown:
				if ( inState >= ShotInterval ) Enter( State.Idle, null );
				break;
		}
	}

	void Fire()
	{
		var mouth = Renderer.TryGetBoneTransform( "ShotPoint", out var bone ) ? bone.Position : Center( GameObject );
		Effect( "ef_en_lan_yh2_muzzle", attach: true, bone: "ShotPoint" );
		Cue( "5092_shoot" );
		// A mortar: lobbed up at ShotAngle so it falls on the target.
		var velocity = Lob( mouth, target.IsValid() ? target.WorldPosition : mouth + WorldRotation.Forward * ShotRange * M, ShotAngle, ShotSpeed * M );
		var go = new GameObject( true, "lander shot" ) { WorldPosition = mouth, WorldRotation = Rotation.LookAt( velocity ) };
		var shot = go.AddComponent<HedgehogBullet>();
		shot.Velocity = velocity;
		shot.Acceleration = Scene.PhysicsWorld.Gravity;
		shot.Lifetime = 6;
		shot.Damage = 10;
		shot.Shooter = GameObject;
		shot.Tracer = "EnemyLander/ef_en_bee_yh1_bullet";
		go.NetworkSpawn();
	}

	protected override void OnDamaged( IDamageable.DamageEvent e )
	{
		if ( Health <= 0 ) return;
		Enter( State.Cooldown, "lan_damage" );
	}
}
