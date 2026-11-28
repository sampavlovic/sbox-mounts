using Sandbox.Npcs;
using System;

namespace HedgehogEngine;

/// <summary>
/// Aero Cannon (EnemyAeroCannon): a cannon hanging in the air on its wings, gravity-free. When a target comes in range it
/// raises its barrel, turns to it, charges and fires straight at it. No stage places one, so its range and timings are guesses.
/// </summary>
[Title( "Aero Cannon" ), Category( "Sonic Generations" ), Icon( "rocket" )]
public sealed class AeroCannon : HedgehogNpc
{
	[Property] public float Range { get; set; } = 15f;          // m
	[Property] public float ChargeTime { get; set; } = 1f;      // ponytail: no placement to read these from
	[Property] public float ShotInterval { get; set; } = 2f;
	[Property] public float ShotSpeed { get; set; } = 10f;      // m/s

	enum State { Folded, Rise, Aim, Charge, Shoot, Cooldown }
	State state;
	GameObject target;
	TimeSince inState;

	protected override string DefaultSoundBank => "EnemyAeroCannon/52ENM_CAN.csb";
	protected override string DefaultEffectArchive => "EnemyAeroCannon";
	protected override (string Clip, float From)[] Gaits { get; } = [("acn_idle_air_loop", 0)];

	protected override void OnStart()
	{
		Faction = Factions.Enemy;
		EffectScale = 0.5f; // the enemy base spawns effects at half its scale (seen in the Moto Bug's code, same base field)
		base.OnStart();
	}

	void Enter( State next, string clip )
	{
		if ( state == State.Charge && next != State.Charge ) Hold( "ef_en_can_yh2_shot_omen", false, bone: "Muzzle" );
		state = next;
		inState = 0;
		Act( clip );
	}

	protected override void Think()
	{
		Movement?.Stop(); // it holds its spot
		switch ( state )
		{
			case State.Folded:
				target = Target( Range * M );
				if ( target is not null ) Enter( State.Rise, "acn_rise" );
				break;

			case State.Rise:
				if ( ActionDone ) Enter( State.Aim, null );
				break;

			case State.Aim:
				target = Target( Range * M );
				if ( target is null ) break;
				Face( target.WorldPosition, 150 );
				if ( Vector3.Dot( (target.WorldPosition - WorldPosition).WithZ( 0 ).Normal, WorldRotation.Forward ) < 0.97f ) break;
				Enter( State.Charge, null );
				Hold( "ef_en_can_yh2_shot_omen", true, bone: "Muzzle" );
				Cue( "5192_chage" );
				break;

			case State.Charge:
				if ( target.IsValid() ) Face( target.WorldPosition, 90 );
				if ( inState < ChargeTime ) break;
				Enter( State.Shoot, "acn_shot" );
				Fire();
				break;

			case State.Shoot:
				if ( ActionDone ) Enter( State.Cooldown, null );
				break;

			case State.Cooldown:
				if ( inState >= ShotInterval ) Enter( State.Aim, null );
				break;
		}
	}

	void Fire()
	{
		var muzzle = Renderer.TryGetBoneTransform( "Muzzle", out var bone ) ? bone.Position : Center( GameObject );
		Effect( "ef_en_can_yh1_muzzle1", attach: true, bone: "Muzzle" );
		Cue( "5192_fire" );
		// Straight at the target, from just above the muzzle (it lies so low a shot from the bone clips the ground).
		var from = muzzle + Vector3.Up * 8;
		var aim = target.IsValid() ? (Center( target ) - from).Normal : WorldRotation.Forward;
		var go = new GameObject( true, "aero cannon shot" ) { WorldPosition = from, WorldRotation = Rotation.LookAt( aim ) };
		var shot = go.AddComponent<HedgehogBullet>();
		shot.Velocity = aim * ShotSpeed * M;
		shot.Damage = 15;
		shot.Shooter = GameObject;
		shot.Tracer = "EnemyAeroCannon/ef_en_bee_yh1_bullet";
		go.NetworkSpawn();
	}
}
