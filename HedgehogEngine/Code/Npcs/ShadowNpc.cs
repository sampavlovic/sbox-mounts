using Sandbox.Npcs;
using System;

namespace HedgehogEngine;

/// <summary>
/// Shadow as an ally, curious like the others: he wanders and goes over to what catches his eye, skating on his jet shoes
/// when he's moving fast. Badniks he sees in any direction get a Chaos Spear: he braces, charges it in his hand and
/// throws, with a breather between. Motions, sounds (52BOS_BSD) and effects are his rival fight's (bsd); his idles and
/// reactions are the hub's (shadow).
/// </summary>
[Title( "Shadow" ), Category( "Sonic Generations" ), Icon( "bolt" )]
public sealed class ShadowNpc : CuriousNpc
{
	const float SpearSpeed = 40f;     // m/s

	/// <summary>How far off a badnik can be for him to throw at it, in metres (he sees all the way round).</summary>
	[Property] public float EngageRange { get; set; } = 15f;

	/// <summary>Seconds between spears.</summary>
	[Property] public float SpearCooldown { get; set; } = 4f;

	/// <summary>Seconds he holds the charge before throwing.</summary>
	[Property] public float ChargeTime { get; set; } = 0.5f;

	protected override string[] Fidgets { get; } = ["sh_idle00", "sh_idle01"];

	// A player gets sized up, another character noticed, a prop puzzled over.
	protected override (string In, string Hold, string Out) Look( GameObject thing )
	{
		if ( thing.Components.Get<PlayerController>() is not null ) return (null, Game.Random.FromArray( new[] { "sh_talk_suspect", "sh_talk_boast" } ), null);
		if ( thing.Components.Get<BaseNpc>() is not null ) return (null, "sh_talk_find", null);
		return (null, "sh_talk_think", null);
	}

	GameObject target;
	TimeSince sinceSpear = 10, charging;

	protected override string DefaultSoundBank => "bsd/52BOS_BSD.csb";

	// His rival-fight voice (English): "What, you?", "Huh" or "Ha" to come along, "Get lost." or "Out of my way!" to
	// stay, "Here it comes!" / "Eat this!" with a Chaos Spear and "Aaargh!" going down.
	const string Voice = "voices/English/bsd/30VCE_BSD_SD_EN.csb";
	protected override (string Bank, string Cue)[] FollowLines => [(Voice, "SD_Act005"), (Voice, "SD_Act015"), (Voice, "SD_Act010")];
	protected override (string Bank, string Cue)[] StayLines => [(Voice, "SD_Act022"), (Voice, "SD_Act023")];
	protected override string DefaultEffectArchive => "bsd";
	protected override (string Clip, float From)[] Gaits { get; } = [("sh_idle_loop", 0), ("sh_run_loop", 0.5f), ("sh_jet_loop", 12)];
	protected override string AirClip => "sh_jump_d_loop";
	// No walk in his sets, and his run is a skating stride whose feet barely sweep, so it can't be paced to the ground:
	// it plays as authored, and when he wanders he moves at a brisk speed it suits.
	protected override float Stroll => 6f;
	protected override bool MatchStride => false;
	float lastJetTime;
	bool jetsOn;
	static readonly string[] JetNodes = ["EffectJet1_L", "EffectJet2_L", "EffectJet3_L", "EffectJet4_L", "EffectJet5_L",
		"EffectJet1_R", "EffectJet2_R", "EffectJet3_R", "EffectJet4_R", "EffectJet5_R"];

	protected override void OnStart()
	{
		Faction = Factions.Ally;
		if ( !IsProxy )
		{
			Health = MaxHealth = 1; // no rings: any hit downs him
			WorldScale = 1.5f;      // the others' size
		}
		base.OnStart();
	}

	// Skating, his shoes burn: the game holds ef_bo_sha_yh2_jet on all ten EffectJet nodes. And they push once per
	// stride, left then right (the cue takes turns); no clip timeline carries it.
	protected override void OnUpdate()
	{
		base.OnUpdate();
		bool skating = Renderer?.Sequence is { Name: "sh_jet_loop" or "sh_jet_l_loop" or "sh_jet_r_loop" };
		if ( !IsProxy && skating != jetsOn )
		{
			jetsOn = skating;
			foreach ( var node in JetNodes ) Hold( "ef_bo_sha_yh2_jet", skating, bone: node );
		}
		if ( !skating || Renderer.Sequence is not { } jet ) { lastJetTime = -1; return; }
		float t = jet.Time % MathF.Max( jet.Duration * 0.5f, 0.01f ); // ponytail: two pushes a cycle, one per foot
		if ( lastJetTime < 0 || t < lastJetTime ) Audio.Play( SoundBank, "5522_jetboots", WorldPosition, 1, GameObject );
		lastJetTime = t;
	}

	protected override void Think()
	{
		// Think only runs on the ground, so an airborne clip still set means he just landed.
		if ( ActionClip == "sh_jump_d_loop" )
		{
			Act( "sh_land_run" );
			Cue( "5522_land" );
		}

		// A spear in hand: hold the charge, throw, recover.
		switch ( ActionClip )
		{
			case "sh_chaos_ready_s" or "sh_chaos_ready_loop":
				if ( target.IsValid() ) FaceAway( target.WorldPosition, 360 );
				if ( ActionClip == "sh_chaos_ready_s" && ActionDone ) Act( "sh_chaos_ready_loop" );
				if ( charging < ChargeTime ) return;
				Hold( "ef_bo_sha_yh2_spear_charge", false, bone: "Hand_R" );
				Act( "sh_chaos_shot" ); // its timeline has the throw's cue
				Throw();
				return;
			case "sh_chaos_shot":
				if ( !ActionDone ) return;
				Act( "sh_chaos_shot_e" );
				return;
		}
		base.Think();
	}

	// Badniks first, whatever he's in the middle of: a spear when his last one's long enough ago.
	protected override bool Interrupt()
	{
		if ( !(Idling || ActionClip == "sh_land_run") || sinceSpear <= SpearCooldown || Target( EngageRange * M ) is not { } badnik ) return false;
		target = badnik;
		sinceSpear = 0;
		charging = 0;
		Movement?.Stop();
		FaceAway( badnik.WorldPosition, 100000 );
		Act( "sh_chaos_ready_s" );
		Hold( "ef_bo_sha_yh2_spear_charge", true, bone: "Hand_R" );
		Say( (Voice, "SD_Act017"), (Voice, "SD_Act018") );
		Settle();
		return true;
	}

	// His spear clips turn his root half round (in the fight he skates ahead and throws back over his shoulder), so he
	// stands with his back to what he's throwing at and the clip brings him round to face it.
	void FaceAway( Vector3 point, float degreesPerSecond ) => Face( WorldPosition * 2 - point, degreesPerSecond );

	void Throw()
	{
		var hand = Renderer.TryGetBoneTransform( "Hand_R", out var bone ) ? bone.Position : Center( GameObject );
		var aim = target.IsValid() ? (Center( target ) - hand).Normal : WorldRotation.Forward;
		var go = new GameObject( true, "chaos spear" ) { WorldPosition = hand, WorldRotation = Rotation.LookAt( aim ) };
		var spear = go.AddComponent<HedgehogBullet>();
		spear.Velocity = aim * SpearSpeed * M;
		spear.Damage = 100;
		spear.Shooter = GameObject;
		spear.Tracer = "bsd/ef_bo_sha_yh2_spear,bsd/ef_bo_sha_yh2_spear_tail"; // the game holds both on the spear
		spear.ImpactEffect = "bsd/ef_bo_sha_yh2_spear_impact";
		spear.ImpactCue = "bsd/52BOS_BSD.csb|5522_spear_impact";
		go.NetworkSpawn();
	}

	// No rings to drop: one hit and he's down.
	protected override GameObject CreateRagdoll()
	{
		Say( (Voice, "SD_Act024") );
		var body = Down( "sh_death_s" );
		Effect( "ef_bo_sha_yh2_collide", Vector3.Up * 20 );
		Cue( "5522_collision" );
		return body;
	}
}
