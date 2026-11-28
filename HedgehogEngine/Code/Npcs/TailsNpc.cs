using Sandbox.Npcs;
using System;

namespace HedgehogEngine;

/// <summary>
/// Tails, curious like Sonic but no fighter: he wanders and goes over to whatever catches his eye, waving at players
/// (tl_call), reacting to other characters and puzzling over props. His motions are the hub's (tails); he has no bank.
/// </summary>
[Title( "Tails" ), Category( "Sonic Generations" ), Icon( "flight" )]
public sealed class TailsNpc : CuriousNpc
{
	protected override string DefaultSoundBank => null;

	// His hub greetings ("Hi", "Hey", "Hey there", "Sonic!", "Yay!") to come along, his mission goodbyes ("See ya!",
	// "See you later!") to stay.
	const string Hub = "voices/English/tails/30VCE_PAM_TL_EN.csb", Mission = "voices/English/MsnTails/30VCE_MIS_TL_EN.csb";
	protected override (string Bank, string Cue)[] FollowLines => [(Hub, "TL_Menu001"), (Hub, "TL_Menu008"), (Hub, "TL_Menu003"), (Hub, "TL_Menu002"), (Hub, "TL_Menu004")];
	protected override (string Bank, string Cue)[] StayLines => [(Mission, "TL_Act022"), (Mission, "TL_Act023")];
	protected override string DefaultEffectArchive => "tails";
	protected override (string Clip, float From)[] Gaits { get; } = [("tl_idle_loop", 0), ("tl_walk_loop", 0.3f), ("tl_run_loop", 3.5f)];
	protected override bool MatchStride => false;
	protected override string[] Fidgets { get; } = ["tl_idle00", "tl_idle01"];

	protected override (string In, string Hold, string Out) Look( GameObject thing )
	{
		if ( thing.Components.Get<PlayerController>() is not null ) return ("tl_call_s", "tl_call_loop", "tl_call_e"); // a wave
		if ( thing.Components.Get<BaseNpc>() is not null ) return (null, Game.Random.FromArray( new[] { "tl_talk_find", "tl_talk_glad", "tl_talk_surprised" } ), null);
		return (null, "tl_talk_think", null);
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

	protected override GameObject CreateRagdoll() => FadeOut( "tl_talk_regret" ); // no death of his own: a regretful look as he fades
}
