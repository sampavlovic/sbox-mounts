using Sandbox.Npcs;
using System;

namespace HedgehogEngine;

/// <summary>
/// Gun Beetle (EnemyBeetle): hovers on its fan with its sensors lit, turns its gun on a target in range, charges
/// and fires. Shots fly at Enemy.prm's gunbeetle ShotSpeedMini plus part of ShotSpeedOffset.
/// </summary>
[Title( "Gun Beetle" ), Category( "Sonic Generations" ), Icon( "bug_report" )]
public sealed class GunBeetle : HedgehogNpc
{
	[Property] public float AttackRange { get; set; } = 15f;   // m
	[Property] public float ChargeTime { get; set; } = 1f;
	[Property] public float ShotInterval { get; set; } = 2f;
	[Property] public float ShotSpeed { get; set; } = 18f;     // m/s: ShotSpeedMini 8 + ShotSpeedOffset 20 / 2, as the Gun Hunter
	/// <summary>Fan speed, degrees per second; no clip turns it.</summary>
	[Property] public float FanSpeed { get; set; } = 1440f;

	enum State { Hover, Ready, Shoot, Cooldown }
	State state;
	GameObject target;
	TimeSince inState;
	float fan;

	protected override string DefaultSoundBank => "EnemyBeetle/52ENM_BTL.csb";
	protected override string DefaultEffectArchive => "EnemyBeetle";
	protected override (string Clip, float From)[] Gaits { get; } = [("btl_gun_idle_loop", 0)];
	protected override string LoopCue => "5132_move";

	protected override void OnStart()
	{
		Faction = Factions.Enemy;
		EffectScale = 0.5f; // the enemy base spawns effects at half its scale (seen in the Moto Bug's code, same base field)
		base.OnStart();
		HoldHere( "ef_en_btl_yh2_eye_light", true, bone: "Effect_Scensor1" );
	}

	// Its fan spins on top of whatever it's doing.
	protected override void OnPreRender()
	{
		if ( !Renderer.IsValid() || Renderer.Model?.Bones.GetBone( "Fan" ) is not { } bone ) return;
		if ( !Renderer.TryGetBoneTransformAnimation( bone, out var world ) ) return;
		fan = (fan + FanSpeed * Time.Delta) % 360;
		Renderer.SetBoneTransform( bone, Renderer.WorldTransform.ToLocal( world.WithRotation( Rotation.FromAxis( Renderer.WorldRotation.Up, fan ) * world.Rotation ) ) );
	}

	void Enter( State next, string clip )
	{
		if ( state != next && next != State.Hover ) Hold( "ef_en_btl_yh2_shot_omen", false, bone: "Effect_Muzzle" );
		state = next;
		inState = 0;
		Act( clip );
	}

	protected override void Think()
	{
		switch ( state )
		{
			case State.Hover:
				target = Target( AttackRange * M );
				if ( target is null ) break;
				Face( target.WorldPosition, 150 );
				if ( Vector3.Dot( (target.WorldPosition - WorldPosition).WithZ( 0 ).Normal, WorldRotation.Forward ) < 0.95f ) break;
				Enter( State.Ready, "btl_gun_shot_ready_s" );
				Hold( "ef_en_btl_yh2_shot_omen", true, bone: "Effect_Muzzle" );
				Cue( "5132_charge" );
				break;

			case State.Ready:
				if ( target.IsValid() ) Face( target.WorldPosition, 90 );
				if ( ActionClip == "btl_gun_shot_ready_s" && ActionDone ) Act( "btl_gun_shot_ready_loop" );
				if ( inState < ChargeTime ) break;
				Enter( State.Shoot, "btl_gun_shot" );
				Fire();
				break;

			case State.Shoot:
				if ( ActionDone ) Enter( State.Cooldown, null );
				break;

			case State.Cooldown:
				if ( inState >= ShotInterval ) Enter( State.Hover, null );
				break;
		}
	}

	void Fire()
	{
		var muzzle = Renderer.TryGetBoneTransform( "Effect_Muzzle", out var bone ) ? bone.Position : Center( GameObject );
		Cue( "5132_shot" );
		var aim = target.IsValid() ? (Center( target ) - muzzle).Normal : WorldRotation.Forward;
		var go = new GameObject( true, "gun beetle shot" ) { WorldPosition = muzzle, WorldRotation = Rotation.LookAt( aim ) };
		var shot = go.AddComponent<HedgehogBullet>();
		shot.Velocity = aim * ShotSpeed * M;
		shot.Damage = 10;
		shot.Shooter = GameObject;
		shot.Tracer = "EnemyBeetle/ef_en_bee_yh1_bullet";
		go.NetworkSpawn();
	}
}
