using Sandbox.Npcs;
using System;

namespace HedgehogEngine;

/// <summary>
/// A character with a mind of its own (Sonic, Tails): it wanders, goes over to whatever catches its eye (a player, another
/// character, a prop), has a look at it and moves on. Players get it running over; anything else it strolls up to.
/// Pressing USE on it has it follow you, or stop, like the sandbox's scientists, with a line from its voice set.
/// Subclasses say how they look at things and what, if anything, comes before curiosity.
/// </summary>
public abstract class CuriousNpc : HedgehogNpc, Component.IPressable
{
	const float FollowDistance = 3f; // metres it keeps from whoever it's following
	const float GiveUpDistance = 40f; // metres behind for long enough and it stops following

	/// <summary>
	/// What it says when asked to follow, and when told to stay: (voice bank, cue) lines, one picked each time. None for
	/// Classic Sonic, who doesn't talk.
	/// </summary>
	protected virtual (string Bank, string Cue)[] FollowLines => [];
	protected virtual (string Bank, string Cue)[] StayLines => [];

	/// <summary>The player it's following, if any. USE on it to toggle.</summary>
	[Sync( SyncFlags.FromHost )] public GameObject Leader { get; set; }
	TimeSince sinceNearLeader;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) => Leader.IsValid()
		? new IPressable.Tooltip( "#npc.action.stop_following", "person_off", null )
		: new IPressable.Tooltip( "#npc.action.follow", "follow_the_signs", null );

	bool IPressable.Press( IPressable.Event e )
	{
		ToggleFollow( e.Source.GameObject );
		return true;
	}

	[Rpc.Host]
	void ToggleFollow( GameObject presser )
	{
		var player = presser?.Root.Components.Get<PlayerController>( FindMode.EverythingInSelfAndDescendants )?.GameObject;
		if ( !player.IsValid() ) return;
		Act( null );
		Movement?.Stop();
		Face( player.WorldPosition, 100000 );
		if ( Leader == player )
		{
			// Says so to their face and stays put a moment, not straight back over to them out of curiosity.
			Leader = null;
			looked[player] = 0;
			Say( StayLines );
			Enter( Mood.Idle, Game.Random.Float( 2, 3 ) );
		}
		else
		{
			Leader = player;
			sinceNearLeader = 0;
			Say( FollowLines );
		}
	}

	/// <summary>One of <paramref name="lines"/>, on every client.</summary>
	protected void Say( params (string Bank, string Cue)[] lines )
	{
		if ( lines.Length == 0 ) return;
		var (bank, cue) = Game.Random.FromArray( lines );
		Cue( cue, bank );
	}

	// Keeps up with its leader: walks when they're close, runs (dashes, for the Sonics) to catch up when they're not.
	void Follow()
	{
		var flat = (Leader.WorldPosition - WorldPosition).WithZ( 0 );
		float metres = flat.Length / M;
		if ( metres < GiveUpDistance ) sinceNearLeader = 0;
		if ( sinceNearLeader > 8 ) { Leader = null; Enter( Mood.Idle, 2 ); return; } // left behind for good
		if ( metres <= FollowDistance )
		{
			Movement?.Stop();
			Face( Leader.WorldPosition, 160 );
			return;
		}
		float speed = Math.Clamp( (metres - FollowDistance) * 2, Stroll, 15 );
		Movement?.MoveTo( Leader.WorldPosition, FollowDistance * M * 0.8f, speed * M );
	}
	protected const float RunSpeed = 9f;      // m/s: running over to a player, or after a badnik
	protected const float StrollSpeed = 1.6f; // m/s: wandering, and walking up to anything else

	/// <summary>How fast it wanders and walks up to things, m/s (Classic Sonic, with no walk, trots).</summary>
	protected virtual float Stroll => StrollSpeed;

	/// <summary>How far off something can be to catch its eye, in metres.</summary>
	[Property] public float CuriosityRange { get; set; } = 15f;

	protected abstract string[] Fidgets { get; }

	/// <summary>Its spin ball, a model of its own (Sonic's, Classic Sonic's), or none.</summary>
	protected virtual string BallModel => null;

	/// <summary>Whether it's curled into its spin ball (synced, so everyone sees the swap).</summary>
	[Sync( SyncFlags.FromHost )] public bool Balled { get; set; }

	GameObject ballPivot;
	SkinnedModelRenderer ball;
	float ballSpin;

	/// <summary>Where its ball and trail sit: halfway up it.</summary>
	protected float Middle => Renderer?.Model is { } m ? m.Bounds.Center.z : 20;

	protected override void OnStart()
	{
		base.OnStart();
		if ( Senses is not null ) Senses.FieldOfView = 360; // it sees all the way round

		// The ball rolls about its middle while it's curled up, in place of its body.
		if ( BallModel is null || Model.Load( BallModel ) is not { IsError: false } model ) return;
		ballPivot = new GameObject( GameObject, false, "spin ball" ) { LocalPosition = Vector3.Up * Middle };
		ballPivot.Flags |= GameObjectFlags.NotNetworked;
		var holder = new GameObject( ballPivot, true, "ball" ) { LocalPosition = -model.Bounds.Center };
		ball = holder.AddComponent<SkinnedModelRenderer>();
		ball.Model = model;
		// Classic Sonic's ball mesh is collapsed until its own spin clip poses it.
		ball.UseAnimGraph = false;
		if ( model.AnimationCount > 0 ) ball.Sequence.Name = model.GetAnimationName( 0 );
		holder.AddComponent<HedgehogCharacter>().Renderer = ball;
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( !ballPivot.IsValid() ) return;
		ballPivot.Enabled = Balled;
		if ( Renderer.IsValid() ) Renderer.RenderType = Balled ? ModelRenderer.ShadowRenderType.ShadowsOnly : ModelRenderer.ShadowRenderType.On;
		if ( !Balled ) return;
		// Kept centred on its mesh bone (the spin clip carries Classic Sonic's ball up off its origin), so it rolls in place.
		if ( ball.IsValid() && ball.TryGetBoneTransform( "mesh_ball", out var mesh ) )
			ball.LocalPosition = -ball.WorldTransform.PointToLocal( mesh.Position ); // bones sit relative to the renderer: no feedback
		ballSpin = (ballSpin + 2160 * Time.Delta) % 360; // forward roll
		ballPivot.LocalRotation = Rotation.FromPitch( ballSpin );
	}

	/// <summary>How it looks at something: an optional way in, the look itself (held a while), an optional way out.</summary>
	protected abstract (string In, string Hold, string Out) Look( GameObject thing );

	/// <summary>Something more pressing than curiosity (Sonic's badniks). True when it took this think.</summary>
	protected virtual bool Interrupt() => false;

	protected enum Mood { Idle, Wander, Approach, Inspect }
	protected Mood mood;
	protected GameObject interest;
	(string In, string Hold, string Out) look;
	Vector3 wanderTo;
	TimeSince inMood;
	float moodTime = 2;
	readonly Dictionary<GameObject, RealTimeSince> looked = new();

	/// <summary>Whether what it's playing is only idling or looking, so something urgent may cut it short.</summary>
	protected bool Idling => ActionClip is null || Fidgets.Contains( ActionClip ) || ActionClip == look.In || ActionClip == look.Hold || ActionClip == look.Out;

	/// <summary>Drop whatever it was looking at and stand a moment (after something urgent took over).</summary>
	protected void Settle() => Enter( Mood.Idle, Game.Random.Float( 1, 2 ) );

	protected override void Think()
	{
		if ( Interrupt() ) return;

		// Following someone: curiosity waits, badniks (above) don't.
		if ( Leader.IsValid() )
		{
			if ( ActionClip is not null && !ActionDone && !Idling ) return;
			if ( ActionClip is not null ) Act( null );
			Follow();
			return;
		}

		if ( mood != Mood.Inspect )
		{
			if ( ActionClip is not null && !ActionDone ) return;
			if ( ActionClip is not null ) Act( null );
		}

		switch ( mood )
		{
			case Mood.Idle:
				Movement?.Stop();
				if ( inMood < moodTime ) break;
				if ( Curiosity() is { } thing )
				{
					interest = thing;
					Enter( Mood.Approach, 12 );
				}
				else if ( Game.Random.Float() < 0.3f )
				{
					Act( Game.Random.FromArray( Fidgets ) );
					Enter( Mood.Idle, Game.Random.Float( 3, 6 ) );
				}
				else
				{
					wanderTo = WorldPosition + Rotation.FromYaw( Game.Random.Float( 0, 360 ) ).Forward * Game.Random.Float( 4, 12 ) * M;
					Enter( Mood.Wander, 10 );
				}
				break;

			case Mood.Wander:
				Movement?.MoveTo( wanderTo, 30, Stroll * M );
				if ( inMood > 0.6f && Speed < 0.05f || inMood > moodTime || WorldPosition.WithZ( 0 ).Distance( wanderTo.WithZ( 0 ) ) < 40 )
					Enter( Mood.Idle, Game.Random.Float( 1.5f, 4 ) );
				break;

			case Mood.Approach:
			{
				if ( !interest.IsValid() ) { Enter( Mood.Idle, 1 ); break; }
				float near = Small( interest ) ? 1.6f * M : 2.6f * M;
				var flat = (interest.WorldPosition - WorldPosition).WithZ( 0 );
				if ( flat.Length <= near * 1.15f || inMood > 0.8f && Speed < 0.05f && flat.Length < near * 3 )
				{
					Movement?.Stop();
					looked[interest] = 0;
					look = Look( interest );
					Act( look.In ?? look.Hold );
					Enter( Mood.Inspect, Game.Random.Float( 2.5f, 4.5f ) );
					break;
				}
				if ( inMood > moodTime ) { looked[interest] = 0; Enter( Mood.Idle, 1 ); break; }
				bool player = interest.Components.Get<PlayerController>() is not null;
				Movement?.MoveTo( interest.WorldPosition, near, (player ? RunSpeed : Stroll * 1.4f) * M );
				break;
			}

			case Mood.Inspect:
				if ( interest.IsValid() ) Face( interest.WorldPosition, 160 );
				if ( look.In is not null && ActionClip == look.In && ActionDone ) Act( look.Hold );
				else if ( ActionClip == look.Hold && inMood > moodTime && (ActionDone || look.Hold.Contains( "loop" )) )
				{
					if ( look.Out is not null ) Act( look.Out );
					else Done();
				}
				else if ( look.Out is not null && ActionClip == look.Out && ActionDone ) Done();
				else if ( ActionClip is null || inMood > moodTime + 6 ) Done(); // never stuck on a look
				break;
		}

		void Done()
		{
			Act( null );
			Enter( Mood.Idle, Game.Random.Float( 1, 3 ) );
		}
	}

	protected void Enter( Mood next, float seconds )
	{
		mood = next;
		inMood = 0;
		moodTime = seconds;
	}

	// Something in reach it hasn't had a look at lately: players and other characters most of all, then props.
	GameObject Curiosity()
	{
		var candidates = new List<(GameObject Thing, float Weight)>();
		foreach ( var player in Scene.GetAll<PlayerController>() )
			candidates.Add( (player.GameObject, 3) );
		foreach ( var npc in Scene.GetAll<BaseNpc>() )
			if ( npc != this && !IsLiveTarget( npc.GameObject ) ) candidates.Add( (npc.GameObject, 2) );
		foreach ( var body in Scene.GetAll<Rigidbody>() )
			// Not a beaten badnik's pieces or anything else about to vanish: nobody crouches over the wreck they just made.
			if ( body.GameObject != GameObject && body.Components.Get<BaseNpc>() is null && body.Components.Get<PlayerController>() is null && body.MotionEnabled
				&& !body.GameObject.Tags.Has( "debris" ) && body.Components.Get<TimedDestroy>() is null )
				candidates.Add( (body.GameObject, 1) );

		var fresh = candidates.Where( c => c.Thing.IsValid() && c.Thing.WorldPosition.Distance( WorldPosition ) <= CuriosityRange * M
			&& (!looked.TryGetValue( c.Thing, out var when ) || when > 45) ).ToList();
		if ( fresh.Count == 0 ) return null;
		float roll = Game.Random.Float( 0, fresh.Sum( c => c.Weight ) );
		foreach ( var (thing, weight) in fresh )
			if ( (roll -= weight) <= 0 ) return thing;
		return fresh[^1].Thing;
	}

	/// <summary>Small enough to crouch down to: under knee height.</summary>
	protected static bool Small( GameObject thing ) => thing.GetBounds().Size.z < 40;

	/// <summary>
	/// No rings to drop and no death of its own (Tails, Classic Sonic): its body plays <paramref name="clip"/>, or stays in
	/// the pose it was hit in, and fades away.
	/// </summary>
	protected GameObject FadeOut( string clip = null )
	{
		var body = Down( clip ?? Renderer?.Sequence.Name );
		body.Components.Get<SkinnedModelRenderer>().Sequence.Looping = clip is null;
		body.Components.Get<TimedDestroy>().Destroy();
		body.AddComponent<FadeAway>();
		return body;
	}

	/// <summary>No rings to drop: one hit and it's down, lying in <paramref name="clip"/> a few seconds.</summary>
	protected GameObject Down( string clip )
	{
		ReleaseHolds();
		var body = new GameObject( false, $"{GameObject.Name} (down)" ) { WorldTransform = WorldTransform };
		var renderer = body.AddComponent<SkinnedModelRenderer>();
		renderer.Model = Renderer?.Model;
		renderer.UseAnimGraph = false;
		renderer.Sequence.Name = clip;
		renderer.Sequence.Looping = false;
		body.AddComponent<HedgehogCharacter>().Renderer = renderer;
		body.AddComponent<TimedDestroy>().Seconds = 5;
		body.Enabled = true;
		body.NetworkSpawn();
		return body;
	}
}

/// <summary>Dithers its renderers away over <see cref="Seconds"/> (hedgehog.shader's HedgehogFade), then goes.</summary>
public sealed class FadeAway : Component
{
	[Property] public float Seconds { get; set; } = 1.2f;
	TimeSince started;

	protected override void OnStart() => started = 0;

	protected override void OnUpdate()
	{
		float shown = 1 - started / Seconds;
		foreach ( var renderer in Components.GetAll<ModelRenderer>( FindMode.EverythingInSelfAndDescendants ) )
			renderer.Attributes.Set( "HedgehogFade", MathF.Max( shown, 0 ) );
		if ( shown <= 0 && !IsProxy ) GameObject.Destroy();
	}
}
