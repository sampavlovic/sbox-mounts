using Sandbox.Npcs;
using System;

namespace HedgehogEngine;

/// <summary>
/// Spinner (EnemySpinner): hovers on its wing, drifts toward a target it sees, and when close charges up and
/// lets off an electric shock that hurts anything around it.
/// </summary>
[Title( "Spinner" ), Category( "Sonic Generations" ), Icon( "flight" )]
public sealed class Spinner : HedgehogNpc
{
	[Property] public float MoveSpeed { get; set; } = 2f;       // m/s
	[Property] public float AttackRange { get; set; } = 3.5f;   // m: starts charging within this
	[Property] public float ShockRadius { get; set; } = 2.5f;   // m
	[Property] public float ChargeTime { get; set; } = 1f;
	[Property] public float ShockTime { get; set; } = 1.5f;
	[Property] public float Cooldown { get; set; } = 2f;

	enum State { Hover, Ready, Shock, Recover }
	State state;
	GameObject target;
	TimeSince inState, sinceZap;

	protected override void OnStart()
	{
		Faction = Factions.Enemy;
		EffectScale = 0.5f; // the enemy base spawns effects at half its scale (seen in the Moto Bug's code, same base field)
		base.OnStart();
	}

	protected override string DefaultSoundBank => "EnemySpinner/52ENM_SPN.csb";
	protected override string DefaultEffectArchive => "EnemySpinner";
	// Its wings are a layer (below), so it idles whether hovering or drifting.
	protected override (string Clip, float From)[] Gaits { get; } = [("spn_idle_loop", 0)];
	protected override string LoopCue => "5022_fly01";

	float wingTime, wingRate = 2;
	BoneCollection.Bone[] spinning;

	// The game plays spn_roll_wing_loop as a "Wing" layer over whatever else the Spinner does, at 2x speed hovering,
	// 1x readying its shock and 3x shocking, easing toward each a fixed share per frame (0.1, 0.2, all at once).
	// Here the layer's poses replace the Body subtree's on top of the playing sequence.
	protected override void OnPreRender()
	{
		if ( !Renderer.IsValid() || Renderer.Model is null || ClipLayers.Get( Renderer.Model, "spn_roll_wing_loop" ) is not { } wing ) return;
		var (target, ease) = ActionClip switch
		{
			"spn_shock_ready_s" or "spn_shock_ready_loop" => (1f, 0.2f),
			"spn_shock_s" or "spn_shock_loop" => (3f, 1f),
			_ => (2f, 0.1f),
		};
		wingRate += (target - wingRate) * (1 - MathF.Pow( 1 - ease, Time.Delta * 60 ));
		wingTime += Time.Delta * wingRate;

		spinning ??= Renderer.Model.Bones.AllBones.Where( b => IsUnder( b, "Body" ) ).OrderBy( b => b.Index ).ToArray();
		var placed = new Dictionary<int, Transform>();
		foreach ( var bone in spinning )
		{
			if ( bone.Parent is not { } parent || !Renderer.TryGetBoneTransformAnimation( bone, out var animated ) || !Renderer.TryGetBoneTransformAnimation( parent, out var parentAnimated ) ) continue;
			var parentNow = placed.GetValueOrDefault( parent.Index, parentAnimated );
			int track = Array.IndexOf( wing.Bones, bone.Name );
			var local = track >= 0 && wing.Sample( track, wingTime ) is { } layered ? layered : parentAnimated.ToLocal( animated );
			var world = parentNow.ToWorld( local );
			placed[bone.Index] = world;
			Renderer.SetBoneTransform( bone, Renderer.WorldTransform.ToLocal( world ) );
		}
	}

	static bool IsUnder( BoneCollection.Bone bone, string root )
	{
		for ( var b = bone; b is not null; b = b.Parent )
			if ( b.Name == root ) return true;
		return false;
	}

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
			case State.Hover:
				target = Target( Senses?.SightRange ?? 1000 );
				if ( target is null )
				{
					Movement?.Stop();
					break;
				}
				Face( target.WorldPosition, 200 );
				if ( Center( target ).Distance( Center( GameObject ) ) > AttackRange * M )
				{
					Movement?.MoveTo( target.WorldPosition, AttackRange * M * 0.7f, MoveSpeed * M, target );
					break;
				}
				Movement?.Stop();
				Enter( State.Ready, "spn_shock_ready_s" );
				Cue( "5022_charge" );
				Hold( "ef_en_spn_yh2_charge", true );
				break;

			case State.Ready:
				if ( ActionClip == "spn_shock_ready_s" && ActionDone ) Act( "spn_shock_ready_loop" );
				if ( inState < ChargeTime ) break;
				Enter( State.Shock, "spn_shock_s" );
				Hold( "ef_en_spn_yh2_charge", false );
				Hold( "ef_en_spn_yh2_discharge", true );
				break;

			case State.Shock:
				if ( ActionClip == "spn_shock_s" && ActionDone ) Act( "spn_shock_loop" );
				// Zaps everything hostile in reach a few times a second while the shock is on.
				if ( sinceZap > 0.4f )
				{
					sinceZap = 0;
					Cue( "5022_spark" );
					foreach ( var npc in Scene.GetAll<BaseNpc>().Select( n => n.GameObject ).Concat( Scene.GetAll<PlayerController>().Select( p => p.GameObject ) ) )
						if ( npc != GameObject && GetDisposition( npc ) == Disposition.Hostile && Center( npc ).Distance( Center( GameObject ) ) <= ShockRadius * M )
							Hit( npc, 8, "shock" );
				}
				if ( inState < ShockTime ) break;
				Enter( State.Recover, "spn_shock_e" );
				Hold( "ef_en_spn_yh2_discharge", false );
				break;

			case State.Recover:
				if ( ActionDone && ActionClip is not null ) Act( null );
				if ( inState >= Cooldown ) Enter( State.Hover, null );
				break;
		}
	}
}
