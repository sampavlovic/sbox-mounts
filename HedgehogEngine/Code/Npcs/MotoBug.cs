using Sandbox.Npcs;
using System;

namespace HedgehogEngine;

/// <summary>
/// Moto Bug (EnemyMotora): crawls about, spots its target, revs up and charges in a straight line, braking when it
/// misses. Defaults are a 3D placement's set data (EnemyMotora3D); MoveSpeedType 0 is 0.5 m/s in the game's table.
/// </summary>
[Title( "Moto Bug" ), Category( "Sonic Generations" ), Icon( "pest_control" )]
public sealed class MotoBug : HedgehogNpc
{
	[Property] public float MoveSpeed { get; set; } = 0.5f;     // m/s
	[Property] public float DashSpeed { get; set; } = 4.5f;     // m/s
	[Property] public float AttackRange { get; set; } = 10f;    // m: starts revving within this (2D placements; 3D ones use 25)
	[Property] public float ChargeTime { get; set; } = 2f;
	[Property] public float TargetLostTime { get; set; } = 3f;
	[Property] public float LookAroundTime { get; set; } = 1.6f;

	enum State { Patrol, Find, Approach, Charge, Rush, Brake, LookAround }
	State state;
	GameObject target;
	Vector3 home, rushDirection;
	TimeSince inState;
	TimeUntil nextWander;

	protected override void OnStart()
	{
		Faction = Factions.Enemy;
		home = WorldPosition;
		EffectScale = 0.5f; // the game spawns all its effects at half the enemy's scale
		base.OnStart();
		if ( IsProxy ) return;
		WorldScale = 0.75f; // it spawns at three quarters size
		Exhaust( true );
	}

	float wheel;

	// Its clips lean it forward over its wheel, so it would turn about a point behind the tyre: the model shifts back to keep
	// the tyre on its origin. And nothing in them turns the tyre, so it rolls here at the speed it's going.
	protected override void OnPreRender()
	{
		if ( !Renderer.IsValid() || Renderer.Model?.Bones.GetBone( "Tire" ) is not { } tire ) return;
		if ( Renderer.TryGetBoneTransformAnimation( tire, out var world ) )
		{
			var local = Renderer.WorldTransform.PointToLocal( world.Position );
			Renderer.LocalPosition = -local.WithZ( 0 ); // bones sit relative to the renderer, so this doesn't feed back
			float radius = MathF.Max( local.z, 1 ) * WorldScale.z;
			wheel = (wheel + Speed * M / radius * Time.Delta * 180 / MathF.PI) % 360;
			var axle = Renderer.WorldRotation.Right;
			Renderer.SetBoneTransform( tire, Renderer.WorldTransform.ToLocal( world.WithRotation( Rotation.FromAxis( axle, wheel ) * world.Rotation ) ) );
		}
	}

	// Its mufflers smoke out of both pipes, except while it revs up and brakes (the game stops and restarts them).
	void Exhaust( bool on )
	{
		foreach ( var pipe in new[] { "Muf_effL", "Muf_effR" } ) Hold( "ef_en_mtr_yh2_exhaust", on, bone: pipe );
	}

	protected override string DefaultSoundBank => "EnemyMotora/52ENM_MTR.csb";
	protected override string DefaultEffectArchive => "EnemyMotora";
	protected override (string Clip, float From)[] Gaits { get; } = [("mtr_idle_loop", 0), ("mtr_move_loop", 0.1f)];
	// Effects follow the game's: the charge glow and brake on the bug itself, the dash trail and its burst too.
	// ponytail: the game hangs the dash pair off two nodes it builds from the bug's transform; they sit at its origin here.
	// Its motor: the dash note while charging along, the crawl hum otherwise while it's rolling.
	protected override string LoopCue => ActionClip is "mtr_rush_s" or "mtr_rush_loop" ? "5062_dash01" : Speed > 0.1f ? "5062_move" : null;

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
			case State.Patrol:
				target = Target( Senses?.SightRange ?? 1000 );
				if ( target is not null )
				{
					Movement?.Stop();
					Enter( State.Find, "mtr_seek" );
					Cue( "5062_seek" );
					break;
				}
				if ( nextWander )
				{
					// Small loops around where it was placed, at its crawl.
					Movement?.MoveTo( home + (Vector3.Random.WithZ( 0 ) * 6 * M), 10, MoveSpeed * M );
					nextWander = Game.Random.Float( 3, 6 );
				}
				break;

			case State.Find:
				if ( target.IsValid() ) Face( target.WorldPosition, 270 );
				if ( !ActionDone ) break;
				Enter( State.Approach, null );
				break;

			case State.Approach:
				target = Target( Senses?.SightRange ?? 1000 );
				if ( target is null )
				{
					Enter( State.Patrol, null );
					break;
				}
				if ( target.WorldPosition.Distance( WorldPosition ) > AttackRange * M )
				{
					Movement?.MoveTo( target.WorldPosition, AttackRange * M * 0.8f, MoveSpeed * 2 * M );
					break;
				}
				Movement?.Stop();
				Enter( State.Charge, "mtr_store_s" );
				Exhaust( false );
				Cue( "5062_excite" );
				Hold( "ef_en_mtr_yh2_charge_tire", true );
				break;

			case State.Charge:
				if ( target.IsValid() ) Face( target.WorldPosition, 180 );
				if ( ActionClip == "mtr_store_s" && ActionDone ) Act( "mtr_store_loop" );
				if ( inState < ChargeTime ) break;
				rushDirection = WorldRotation.Forward;
				Enter( State.Rush, "mtr_rush_s" );
				Exhaust( true );
				Hold( "ef_en_mtr_yh2_charge_tire", false );
				Effect( "ef_en_mtr_yh2_startdash" );
				Hold( "ef_en_mtr_yh2_dash", true );
				Cue( "5062_dash01" );
				break;

			case State.Rush:
				if ( ActionClip == "mtr_rush_s" && ActionDone ) Act( "mtr_rush_loop" );
				// Straight ahead: it commits to the line it revved on.
				Movement?.MoveTo( WorldPosition + rushDirection * 4 * M, 1, DashSpeed * M );
				if ( target.IsValid() && Center( target ).Distance( Center( GameObject ) ) < 40 )
				{
					Hit( target, 15, "motobug" );
					Movement?.Stop();
					Hold( "ef_en_mtr_yh2_dash", false );
					Enter( State.Brake, "mtr_clash" );
					Exhaust( false );
					Cue( "5062_hit" );
					break;
				}
				bool passed = !target.IsValid() || Vector3.Dot( target.WorldPosition - WorldPosition, rushDirection ) < 0;
				if ( passed || inState > TargetLostTime || inState > 0.5f && Speed < DashSpeed * 0.2f )
				{
					Movement?.Stop();
					Hold( "ef_en_mtr_yh2_dash", false );
					Enter( State.Brake, "mtr_brake" );
					Exhaust( false );
					Effect( "ef_en_mtr_yh2_brake" );
					Cue( "5062_brake" );
				}
				break;

			case State.Brake:
				if ( ActionDone ) Enter( State.LookAround, "mtr_look" );
				break;

			case State.LookAround:
				if ( inState < LookAroundTime && !ActionDone ) break;
				Enter( State.Patrol, null );
				Exhaust( true );
				break;
		}
	}
}
