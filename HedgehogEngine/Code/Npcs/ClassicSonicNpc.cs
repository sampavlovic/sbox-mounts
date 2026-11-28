using Sandbox.Npcs;
using System;

namespace HedgehogEngine;

/// <summary>
/// Classic Sonic: curious like the others, and no homing attack. A badnik in sight gets him running at it, and once
/// it's in reach he jumps on it curled in his spin ball, smashes it and bounces off. Sounds are his own bank's
/// (SonicClassic/21PLY_SNC_PAM), effects his archive's.
/// </summary>
[Title( "Classic Sonic" ), Category( "Sonic Generations" ), Icon( "sports_handball" )]
public sealed class ClassicSonicNpc : CuriousNpc
{
	const float BounceVelocity = 9f; // m/s up off a badnik he lands on
	const float JumpVelocity = 7f;   // m/s up: his jump is the same height wherever it's aimed

	/// <summary>How far off a badnik can be for him to go after it, in metres.</summary>
	[Property] public float EngageRange { get; set; } = 14f;

	/// <summary>How close he gets before jumping on it, in metres.</summary>
	[Property] public float JumpRange { get; set; } = 4f;

	/// <summary>Seconds between jumps.</summary>
	[Property] public float JumpCooldown { get; set; } = 2.5f;

	GameObject jumpTarget;
	TimeSince jumped, sinceJump = 10;

	protected override string DefaultSoundBank => "SonicClassic/21PLY_SNC_PAM.csb";
	protected override string DefaultEffectArchive => "SonicClassic";
	protected override string BallModel => "mount://sonicgenerations/SonicClassic/chr_classic_sonic_spin.vmdl";
	protected override (string Clip, float From)[] Gaits { get; } = [("sc_idle_loop", 0), ("sc_run_loop", 0.3f), ("sc_dash_loop", 9)];
	protected override string AirClip => "sc_jump_loop";
	protected override float Stroll => 4f; // no walk in his set: he trots on his run, paced to his feet (MatchStride)
	protected override string FootstepCue => Speed > 6 ? "2001_fst_run_stn" : "2001_fst_wlk_stn";
	protected override float FootstepVolume => 0.9f;
	protected override string[] Fidgets { get; } = ["sc_idle00", "sc_idle01", "sc_idle02"];

	// The held poses from his result screens, without their long lead-ins: a point for players, a thumbs-up for other
	// characters; small things he crouches down to, tall ones he looks up at.
	protected override (string In, string Hold, string Out) Look( GameObject thing )
	{
		if ( thing.Components.Get<PlayerController>() is not null ) return (null, "sc_result01_loop", null);
		if ( thing.Components.Get<BaseNpc>() is not null ) return (null, "sc_result02_loop", null);
		if ( Small( thing ) ) return ("sc_idle_squat", "sc_squat_loop", "sc_squat_idle");
		return thing.GetBounds().Maxs.z > GameObject.GetBounds().Maxs.z ? (null, "sc_look_up_loop", null) : (null, "sc_result_look", null);
	}

	protected override void OnStart()
	{
		Faction = Factions.Ally;
		if ( !IsProxy )
		{
			Health = MaxHealth = 1; // no rings: any hit downs him
			WorldScale = 1.5f;      // Sonic's size
		}
		base.OnStart();
	}

	protected override void Think()
	{
		if ( jumpTarget is not null ) return; // still leaving the ground

		// Think only runs on the ground, so his jump clip still set means he just landed.
		if ( ActionClip is "sc_jump_s" or "sc_jump_loop" )
		{
			Balled = false;
			Act( "sc_jump_e" );
			Cue( "2001_fst_lnd_stn" );
		}
		base.Think();
	}

	protected override bool Interrupt()
	{
		if ( !(Idling || ActionClip == "sc_jump_e") || Target( EngageRange * M ) is not { } badnik ) return false;
		var flat = (badnik.WorldPosition - WorldPosition).WithZ( 0 );
		if ( flat.Length <= JumpRange * M && sinceJump > JumpCooldown )
		{
			Jump( badnik );
		}
		else
		{
			if ( ActionClip is not null ) Act( null );
			Face( badnik.WorldPosition, 540 );
			if ( flat.Length > JumpRange * M * 0.8f ) Movement?.MoveTo( badnik.WorldPosition, JumpRange * M * 0.7f, RunSpeed * M );
			else Movement?.Stop();
		}
		Settle();
		return true;
	}

	// A spin jump that comes down on it: always the same height, with just enough forward speed to land on its middle.
	void Jump( GameObject target )
	{
		Movement?.Stop();
		Face( target.WorldPosition, 100000 );
		jumpTarget = target;
		jumped = 0;
		sinceJump = 0;
		Act( "sc_jump_s" );
		Balled = true;
		Cue( "2001_jump" );
		Cue( "2001_spin01_cl" );
		float g = Scene.PhysicsWorld.Gravity.Length, up = JumpVelocity * M * WorldScale.z;
		var from = Center( GameObject ); var to = Center( target );
		float time = (up + MathF.Sqrt( MathF.Max( up * up - 2 * g * (to.z - from.z), 0 ) )) / g; // until it comes down to its height
		Launch( (to - from).WithZ( 0 ) / MathF.Max( time, 0.1f ) + Vector3.Up * up );
	}

	protected override void OnFixedUpdate()
	{
		if ( IsProxy || jumpTarget is null ) return;
		if ( !jumpTarget.IsValid() || !IsLiveTarget( jumpTarget ) || jumped > 1.5f )
		{
			jumpTarget = null;
			return;
		}

		// Touching it curled up (or landing on top of it): it's done for, and he bounces off it.
		if ( jumped > 0.1f && jumpTarget.GetBounds().Grow( 8 ).Overlaps( GameObject.GetBounds() ) )
		{
			Effect( "ef_ch_snc_yh1_attack_hit", WorldTransform.PointToLocal( Center( jumpTarget ) ) );
			Hit( jumpTarget, 100, "spin" );
			jumpTarget = null;
			Launch( Vector3.Up * BounceVelocity * M - WorldRotation.Forward * 40 );
		}
	}

	// His death is the classic one: up in the air, then straight down through the floor and out of sight.
	protected override GameObject CreateRagdoll()
	{
		Balled = false;
		var body = Down( "sc_dead_u" );
		body.Components.Get<TimedDestroy>().Destroy();
		body.AddComponent<ClassicDeath>();
		return body;
	}
}

/// <summary>
/// Classic Sonic's death: thrown up facing the camera, as the old games show it, then falling straight through the floor
/// (no collision), and gone.
/// </summary>
public sealed class ClassicDeath : Component
{
	const float Launch = 9f, Gravity = 22f; // m/s, m/s² (in metres; scaled to the body)
	float velocity;
	TimeSince started;

	protected override void OnStart()
	{
		velocity = Launch * ModelLoader.Scale * WorldScale.z;
		started = 0;
	}

	protected override void OnUpdate()
	{
		velocity -= Gravity * ModelLoader.Scale * WorldScale.z * Time.Delta;
		WorldPosition += Vector3.Up * velocity * Time.Delta;
		// Whoever's watching sees his front.
		if ( Scene.Camera is { } camera && (camera.WorldPosition - WorldPosition).WithZ( 0 ) is { IsNearZeroLength: false } toCamera )
			WorldRotation = Rotation.LookAt( toCamera );
		if ( velocity < 0 && Components.Get<SkinnedModelRenderer>() is { } renderer && renderer.Sequence.Name != "sc_dead_d" )
			renderer.Sequence.Name = "sc_dead_d";
		if ( started > 2.5f && !IsProxy ) GameObject.Destroy();
	}
}
