using Sandbox.Npcs;
using System;

namespace HedgehogEngine;

/// <summary>
/// Modern Sonic, free and curious: he wanders, goes over to whatever catches his eye (a player, another character, a
/// prop), has a look at it (crouching for small things) and moves on. Badniks he sees in any direction come first, dealt
/// with the way the game does: a jump into his spin ball, a homing attack, and a trick off the bounce, with a breather
/// between. Tuning is his own, from #Sonic/Sonic.prm.xml; sounds are his own bank's (22PLY_SNC_PAM).
/// </summary>
[Title( "Sonic" ), Category( "Sonic Generations" ), Icon( "directions_run" )]
public sealed class SonicNpc : CuriousNpc
{
	const float JumpPower = 10f;               // JumpPower (2D/short); 17 for a full 3D jump
	const float HomingSpeed = 50.3f;           // HomingSpeed
	const float HomingUpVelocity = 18f;        // HomingAttackAfterUpVelocity
	const float HomingDelay = 0.2f;            // into the jump before he locks on and dashes

	/// <summary>How far off a badnik can be for him to go after it, in metres (he sees all the way round).</summary>
	[Property] public float EngageRange { get; set; } = 18f;

	/// <summary>How close he gets before the homing attack, in metres. His lock-on reaches 21.1.</summary>
	[Property] public float HomingRange { get; set; } = 10f;

	/// <summary>Seconds between homing attacks.</summary>
	[Property] public float HomingCooldown { get; set; } = 3f;



	protected override string[] Fidgets { get; } = ["sn_idle00", "sn_idle01", "sn_idle02", "sn_idle03", "sn_idle05"];

	// The held poses from his result screens, without their long lead-ins: a point for players, a relaxed one for other
	// characters; small things he crouches down to, anything else he gives a look.
	protected override (string In, string Hold, string Out) Look( GameObject thing )
	{
		if ( thing.Components.Get<PlayerController>() is not null ) return (null, "sn_result01_loop", null);
		if ( thing.Components.Get<BaseNpc>() is not null ) return (null, "sn_result02_loop", null);
		return Small( thing ) ? ("sn_stand_squat", "sn_squat_loop", "sn_squat_stand") : (null, "sn_result_look", null);
	}

	GameObject homingTarget;
	TimeSince homingStarted, sinceHoming = 10;
	bool dashing;

	protected override string DefaultSoundBank => "Sonic/22PLY_SNC_PAM.csb";
	// His in-stage voice set (English) is mostly shouts and grunts: "Yes!" / "All right!" (one cue, picked between) and a
	// "Yeah!" to come along, "Yes!" / "All right!" or a "Hah!" to stay.
	const string Voice = "voices/English/SonicVoice/32VCE_ACT_SN_EN.csb";
	protected override (string Bank, string Cue)[] FollowLines => [(Voice, "3002_success01"), (Voice, "3002_success01"), (Voice, "3002_action05")];
	protected override (string Bank, string Cue)[] StayLines => [(Voice, "3002_success01"), (Voice, "3002_strain")];
	protected override string DefaultEffectArchive => "Sonic";
	// The game's gait table (SonicGenerations.exe's animation set for Sonic) gives each loop the speed it's made for:
	// Walk 1.35, WalkFast 2, Jog 3.3, Run 9, Dash 12, Jet 13 m/s. Each plays at normal speed at its own and faster or
	// slower with him, and he changes gait about where two meet. Thresholds here are 1.5 times those, his size (run
	// starts a little early, so running over to a player at 9 m/s is a run, not a frantic jog).
	protected override (string Clip, float From)[] Gaits { get; } = [("sn_idle_loop", 0), ("sn_walk_loop", 0.3f), ("sn_walk_fast_loop", 2.5f), ("sn_jog_loop", 3.9f), ("sn_run_loop", 7.5f), ("sn_dash_loop", 15.6f), ("sn_jet_loop", 18.7f)];
	protected override float? GaitPace( string clip ) => clip switch
	{
		"sn_walk_loop" => 1.35f,
		"sn_walk_fast_loop" => 2,
		"sn_jog_loop" => 3.3f,
		"sn_run_loop" => 9,
		"sn_dash_loop" => 12,
		"sn_jet_loop" => 13,
		_ => base.GaitPace( clip ),
	};
	protected override string AirClip => "sn_jump_loop";
	protected override string FootstepCue => Speed > 6 ? "2002_fst_run_stn" : "2002_fst_wlk_stn";
	protected override float FootstepVolume => 0.9f;

	protected override void OnStart()
	{
		Faction = Factions.Ally;
		if ( !IsProxy )
		{
			Health = MaxHealth = 1; // no rings: any hit downs him
			WorldScale = 1.5f;      // he spawns half again as big
		}
		base.OnStart();
	}

	protected override string BallModel => "mount://sonicgenerations/Sonic/chr_Sonic_spin_HD.vmdl";

	protected override void Think()
	{
		if ( homingTarget is not null ) return; // the ground probe can still see the floor the frame he launches

		// Think only runs on the ground, so an airborne clip still set means he just landed.
		if ( ActionClip is "sn_jump_loop" or "sn_jump_s" || ActionClip?.StartsWith( "sn_homing" ) == true )
		{
			Balled = false;
			Act( "sn_landing_s" );
			Effect( "ef_ch_sns_yh1_jump_landing", archive: "SonicActionCommon" );
			Cue( "2002_fst_lnd_stn" );
		}
		base.Think();
	}

	// Badniks first, whatever he's in the middle of (a fidget, a look or a landing never holds him up).
	protected override bool Interrupt()
	{
		if ( !(Idling || ActionClip == "sn_landing_s") || Target( EngageRange * M ) is not { } badnik ) return false;
		float distance = badnik.WorldPosition.Distance( WorldPosition );
		if ( distance <= HomingRange * M )
		{
			Movement?.Stop();
			Face( badnik.WorldPosition, 540 );
			if ( sinceHoming > HomingCooldown ) Jump( badnik );
			else if ( ActionClip is not null ) Act( null );
		}
		else
		{
			if ( ActionClip is not null ) Act( null );
			Movement?.MoveTo( badnik.WorldPosition, HomingRange * M * 0.8f, RunSpeed * M );
		}
		Settle();
		return true;
	}

	// The jump that starts a homing attack: up into his ball, then the dash once he's off the ground.
	void Jump( GameObject target )
	{
		Movement?.Stop();
		homingTarget = target;
		homingStarted = 0;
		dashing = false;
		sinceHoming = 0;
		Face( target.WorldPosition, 100000 );
		Act( "sn_jump_s" );
		Balled = true;
		Cue( "2002_jump" );
		Launch( Vector3.Up * JumpPower * M );
	}

	protected override void OnFixedUpdate()
	{
		if ( IsProxy || homingTarget is null ) return;

		if ( !homingTarget.IsValid() || !IsLiveTarget( homingTarget ) || homingStarted > 1.5f )
		{
			homingTarget = null;
			Hold( "ef_ch_sng_yh1_spinattack", false );
			Act( "sn_jump_loop" );
			return;
		}
		if ( homingStarted < HomingDelay ) return;

		var toTarget = Center( homingTarget ) - Center( GameObject );
		if ( !dashing )
		{
			// Lock-on: the homing dash, in his ball, trailing its effect.
			dashing = true;
			Cue( "2002_homing" );
			Hold( "ef_ch_sng_yh1_spinattack", true, Vector3.Up * Middle );
		}

		if ( toTarget.Length < 48 )
		{
			Effect( "ef_ch_sng_yh1_attack_hit", WorldTransform.PointToLocal( Center( homingTarget ) ) );
			Hit( homingTarget, 100, "homing" );
			homingTarget = null;
			sinceHoming = 0;
			Hold( "ef_ch_sng_yh1_spinattack", false );

			// The bounce: out of the ball into one of his six tricks, with its sparkle.
			Balled = false;
			int trick = Game.Random.Int( 0, 5 );
			Act( $"sn_homing_act{trick:00}" );
			Effect( $"ef_ch_sng_yh1_jump_trick{trick % 5 + 1}", Vector3.Up * 20, attach: true );
			Launch( Vector3.Up * HomingUpVelocity * M - WorldRotation.Forward * 60 );
			return;
		}
		if ( GetComponent<Rigidbody>() is { } body ) body.Velocity = toTarget.Normal * HomingSpeed * M;
	}

	// No rings to drop: one hit and he's down, like the game with an empty ring count.
	protected override GameObject CreateRagdoll()
	{
		Balled = false;
		Say( (Voice, "3002_dead") ); // "Whoa!"
		var body = Down( "sn_dead" );
		Effect( "ef_ch_sns_yh1_damage1", Vector3.Up * 20, archive: "SonicActionCommon" );
		return body;
	}
}
