using Sandbox.Npcs;
using System;

namespace HedgehogEngine;

/// <summary>
/// Crabmeat (EnemyGanigani): scuttles about, spots its target, and either snaps its pincers when it's within
/// DistanceStepMove or braces and fires a missile from a claw when it's within DistanceMissile. Defaults are
/// EnemyGanigani3D set data.
/// </summary>
[Title( "Crabmeat" ), Category( "Sonic Generations" ), Icon( "set_meal" )]
public sealed class Crabmeat : HedgehogNpc
{
	[Property] public float MoveSpeed { get; set; } = 1.8f;        // m/s: the pace gan_move_loop's feet step at (the set's 0.5 skates)
	[Property] public float DistanceMissile { get; set; } = 10f;   // m: fires within this
	[Property] public float DistanceStepMove { get; set; } = 3f;   // m: pinches within this
	[Property] public float ChargeTime { get; set; } = 1f;
	[Property] public float SpeedMissile { get; set; } = 10f;      // m/s
	[Property] public float TurnTime { get; set; } = 0.5f;
	[Property] public float SeekSpanTime { get; set; } = 5f;       // s between re-seeking a target it lost

	enum State { Wander, Seek, Approach, Brace, Shoot, Pinch, Perform }
	State state;
	GameObject target;
	Vector3 home, wanderTo;
	TimeSince inState;
	TimeUntil nextWander;
	bool hit;

	protected override string DefaultSoundBank => "EnemyGanigani/52ENM_GAN.csb";
	protected override string DefaultEffectArchive => "EnemyGanigani";
	protected override (string Clip, float From)[] Gaits { get; } = [("gan_idle_loop", 0), ("gan_move_loop", 0.1f)];
	protected override string LoopCue => Speed > 0.1f ? "5071_move" : null;
	// gan_move_loop's root bones drift opposite ways and cancel, so its measured pace is bogus: play it as authored.
	protected override bool MatchStride => false;

	protected override void OnStart()
	{
		Faction = Factions.Enemy;
		EffectScale = 0.5f; // the enemy base spawns effects at half its scale (seen in the Moto Bug's code, same base field)
		home = wanderTo = WorldPosition;
		base.OnStart();
		// The navmesh mover turns NPCs to face where they're going; a crab goes sideways, so it turns itself (Scuttle).
		if ( Movement.IsValid() ) Movement.TurnSpeed = 0;
	}

	// gan_move_loop steps to its right, so it travels side-on: it turns until where it's heading is on its right, then goes.
	void Scuttle( Vector3 to, float stopDistance )
	{
		var heading = (to - WorldPosition).WithZ( 0 );
		if ( heading.Length <= stopDistance ) { Movement?.Stop(); return; }
		Face( WorldPosition + Vector3.Cross( Vector3.Up, heading ), 180 / TurnTime );
		if ( Vector3.Dot( WorldRotation.Right, heading.Normal ) > 0.9f ) Movement?.MoveTo( to, stopDistance, MoveSpeed * M );
		else Movement?.Stop();
	}

	void Enter( State next, string clip )
	{
		if ( state != next ) ReleaseHolds();
		state = next;
		inState = 0;
		Act( clip );
	}

	protected override void Think()
	{
		switch ( state )
		{
			case State.Wander:
				target = Target( Senses?.SightRange ?? 1000 );
				if ( target is not null )
				{
					Movement?.Stop();
					Enter( State.Seek, "gan_seek" );
					Cue( "5072_seek" );
					break;
				}
				if ( nextWander )
				{
					wanderTo = home + Vector3.Random.WithZ( 0 ) * 3 * M;
					nextWander = Game.Random.Float( 3, 6 );
				}
				Scuttle( wanderTo, 10 );
				break;

			case State.Seek:
				if ( target.IsValid() ) Face( target.WorldPosition, 180 / TurnTime );
				if ( !ActionDone ) break;
				Cue( "5072_excite" );
				Enter( State.Approach, "gan_excite" );
				break;

			case State.Approach:
				target = Target( Senses?.SightRange ?? 1000 );
				if ( target is null ) { Enter( State.Wander, null ); break; }
				if ( ActionClip is not null && !ActionDone ) break;
				if ( ActionClip is not null ) Act( null );
				float distance = target.WorldPosition.Distance( WorldPosition );
				if ( distance <= DistanceStepMove * M )
				{
					Movement?.Stop();
					hit = false;
					Enter( State.Pinch, "gan_atk_near" );
					break;
				}
				if ( distance <= DistanceMissile * M )
				{
					Movement?.Stop();
					Enter( State.Brace, "gan_shot_h_kamae_s" );
					break;
				}
				Scuttle( target.WorldPosition, DistanceMissile * M * 0.8f );
				break;

			case State.Brace:
				if ( target.IsValid() ) Face( target.WorldPosition, 180 / TurnTime );
				if ( ActionClip == "gan_shot_h_kamae_s" && ActionDone ) Act( "gan_shot_h_kamae_loop" );
				if ( inState < ChargeTime ) break;
				Enter( State.Shoot, "gan_shot_h" );
				Fire( "MissilePoint_L" );
				Fire( "MissilePoint_R" );
				break;

			case State.Shoot:
				if ( ActionDone ) Enter( State.Approach, "gan_shot_h_kamae_e" );
				break;

			case State.Pinch:
				if ( !hit && inState > 0.3f && target.IsValid() && target.WorldPosition.Distance( WorldPosition ) <= DistanceStepMove * M * 1.3f )
				{
					hit = true;
					Hit( target, 15, "crabmeat" );
					Enter( State.Perform, "gan_perform" );
					Cue( "5072_perform" );
					break;
				}
				if ( ActionDone ) Enter( State.Approach, null );
				break;

			case State.Perform:
				if ( ActionDone ) Enter( State.Approach, null );
				break;
		}
	}

	void Fire( string claw )
	{
		var point = Renderer.TryGetBoneTransform( claw, out var bone ) ? bone.Position : Center( GameObject );
		Effect( "ef_en_gan_yh2_muzzle", attach: true, bone: claw );
		Cue( claw.EndsWith( "_L" ) ? "5072_shoot00" : "5072_shoot03" );
		var aim = target.IsValid() ? (Center( target ) - point).Normal : WorldRotation.Forward;
		var go = new GameObject( true, "crabmeat missile" ) { WorldPosition = point, WorldRotation = Rotation.LookAt( aim ) };
		var shot = go.AddComponent<HedgehogBullet>();
		shot.Velocity = aim * SpeedMissile * M;
		shot.Damage = 15;
		shot.Shooter = GameObject;
		shot.Tracer = "EnemyGanigani/ef_en_gan_yh2_missile";
		shot.ModelPath = "mount://sonicgenerations/EnemyGanigani/enm_ganigani_missile_HD.vmdl";
		go.NetworkSpawn();
	}
}
