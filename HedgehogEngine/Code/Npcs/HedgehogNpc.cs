using Sandbox.Npcs;
using System;

namespace HedgehogEngine;

/// <summary>
/// A Generations character on s&amp;box's NPC base. Its model has no animation graph, only the game's clips, so it
/// plays them directly, blended: a host-chosen action clip when there is one (synced), otherwise a gait picked from
/// how fast it's moving, played at the rate its feet need. Sounds come from its .csb bank and effects from its
/// .gte files, on every client. Speeds and ranges in subclasses are the game's, in metres; <see cref="M"/> converts.
/// </summary>
public abstract class HedgehogNpc : BaseNpc
{
	/// <summary>Metres to inches, the unit the game's set data and parameter files use.</summary>
	protected const float M = ModelLoader.Scale;

	/// <summary>The one-shot or held clip the host has the NPC doing, or null to move by gait.</summary>
	[Sync( SyncFlags.FromHost )] public string ActionClip { get; set; }

	/// <summary>Pieces flung apart when it's destroyed, like the game's badniks: model paths, authored in place.</summary>
	[Property] public List<string> BreakPieces { get; set; } = new();

	/// <summary>Its sound bank, as archive/file.csb (EnemyMotora/52ENM_MTR.csb).</summary>
	[Property] public string SoundBank { get; set; }

	/// <summary>The archive its effects are looked up from first.</summary>
	[Property] public string EffectArchive { get; set; }

	/// <summary>Its own bank and effect archive, used when the prefab doesn't say (older cached prefabs don't).</summary>
	protected abstract string DefaultSoundBank { get; }
	protected abstract string DefaultEffectArchive { get; }

	/// <summary>Scale its effects spawn at: the game spawns the Moto Bug's at half its size, for instance.</summary>
	[Property] public float EffectScale { get; set; } = 1;

	TimeSince actionTime, gaitTime;
	Vector3 lastPosition;
	float speed, lastCycle;
	string gait;
	readonly Dictionary<string, GameObject> heldEffects = new();

	/// <summary>Planar speed in metres per second, smoothed over a few frames.</summary>
	protected float Speed => speed / M;

	/// <summary>Gaits by the speed (m/s) they start at, slowest first: idle, walk, run...</summary>
	protected abstract (string Clip, float From)[] Gaits { get; }

	/// <summary>The clip while airborne with nothing else to do, or null to keep the gait.</summary>
	protected virtual string AirClip => null;

	/// <summary>The footstep cue for a moving gait, or null.</summary>
	protected virtual string FootstepCue => null;

	/// <summary>How loud its footsteps play.</summary>
	protected virtual float FootstepVolume => 0.6f;

	/// <summary>Whether gaits play at the rate their feet cover the ground. Sonic's stylised cycles don't track it.</summary>
	protected virtual bool MatchStride => true;

	/// <summary>The speed a gait's loop is made for (m/s at normal size): measured from its feet, unless the game says.</summary>
	protected virtual float? GaitPace( string clip ) => ClipSpeeds.Get( Renderer?.Model, clip );

	/// <summary>A cue held looping for as long as this returns it (an engine hum, wings), on every client.</summary>
	protected virtual string LoopCue => null;

	SoundHandle[] loopHandles = [];
	string loopCue;
	float lastClipTime;
	string lastClip;

	protected override void OnStart()
	{
		// Physics impacts hurt (a physgun throw, a hard fall). Prefabs built before this disabled them with a safe speed
		// above the fatal one; Sonic's own jumps and bounces are launches, which never hurt anyway.
		if ( MaxSafeImpactSpeed >= FatalImpactSpeed ) MaxSafeImpactSpeed = 350;
		if ( string.IsNullOrEmpty( SoundBank ) ) SoundBank = DefaultSoundBank;
		if ( string.IsNullOrEmpty( EffectArchive ) ) EffectArchive = DefaultEffectArchive;
		base.OnStart();
		lastPosition = WorldPosition;
		if ( Renderer.IsValid() ) Renderer.Sequence.Blending = true;
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();

		float moved = (WorldPosition - lastPosition).WithZ( 0 ).Length / MathF.Max( Time.Delta, 1e-4f );
		lastPosition = WorldPosition;
		speed = MathX.Lerp( speed, moved, 1 - MathF.Exp( -6f * Time.Delta ) );

		UpdateLoop();
		if ( ActionClip is not null )
		{
			Play( ActionClip, 1 );
			Timeline( ActionClip );
			return;
		}

		var clip = IsAirborne && AirClip is not null ? AirClip : Gait();
		// Gaits play at the pace the feet would cover the ground at, so they don't skate.
		float rate = MatchStride && GaitPace( clip ) is > 0.3f and var pace && Speed > 0.1f ? Math.Clamp( Speed / (pace * WorldScale.z), 0.5f, 3.5f ) : 1; // a scaled-up character strides further
		Play( clip, rate );
		if ( !Timeline( clip ) ) Footsteps( clip );
	}

	protected override void OnDestroy()
	{
		foreach ( var h in loopHandles ) h?.Stop( 0.1f );
		base.OnDestroy();
	}

	void UpdateLoop()
	{
		var cue = LoopCue;
		if ( cue == loopCue && (cue is null || loopHandles.Any( h => h.IsValid() )) ) return;
		foreach ( var h in loopHandles ) h?.Stop( 0.15f );
		loopCue = cue;
		loopHandles = cue is null ? [] : Audio.Play( SoundBank, cue, WorldPosition, 1, GameObject, looping: true );
	}

	// The clip's own sound events (its .tbbin), fired as playback crosses their frames. False when it has none.
	bool Timeline( string clip )
	{
		var events = ClipEvents.Get( Renderer?.Model, clip );
		if ( events.Length == 0 || !Renderer.IsValid() || Renderer.Sequence.Name != clip ) return events.Length > 0;
		float now = Renderer.Sequence.Time, before = clip == lastClip ? lastClipTime : -1;
		lastClip = clip;
		lastClipTime = now;
		bool wrapped = now < before; // a loop came round
		foreach ( var e in events )
		{
			if ( wrapped ? e.Time > before || e.Time <= now : e.Time > before && e.Time <= now )
			{
				var at = e.Bone is not null && Renderer.TryGetBoneTransform( e.Bone, out var bone ) ? bone.Position : WorldPosition;
				Audio.Play( e.Bank, e.Cue, at, 1, GameObject );
			}
		}
		return true;
	}

	// The gait for the current speed, with some hysteresis so it doesn't flicker at a boundary.
	string Gait()
	{
		var gaits = Gaits;
		int current = Array.FindIndex( gaits, g => g.Clip == gait );
		int wanted = Math.Max( Array.FindLastIndex( gaits, g => Speed >= g.From ), 0 );
		if ( current < 0 ) current = wanted;
		else if ( gaitTime > 0.25f )
		{
			if ( wanted > current && Speed > gaits[wanted].From * 1.15f + 0.1f ) current = wanted;
			else if ( wanted < current && Speed < gaits[current].From * 0.85f ) current = wanted;
		}
		if ( gaits[current].Clip != gait ) gaitTime = 0;
		return gait = gaits[current].Clip;
	}

	void Play( string clip, float rate )
	{
		if ( !Renderer.IsValid() || clip is null ) return;
		Renderer.PlaybackRate = rate;
		if ( Renderer.Sequence.Name == clip ) return;
		Renderer.Sequence.Name = clip;
		Renderer.Sequence.Looping = clip.Contains( "loop", StringComparison.OrdinalIgnoreCase );
	}

	// A footfall at each half of a moving gait's cycle.
	void Footsteps( string clip )
	{
		float cycle = Renderer.IsValid() && Renderer.Sequence.Name == clip ? Renderer.Sequence.TimeNormalized % 1 : 0;
		bool step = Speed > 0.3f && !IsAirborne && (lastCycle < 0.25f && cycle >= 0.25f || lastCycle < 0.75f && cycle >= 0.75f);
		lastCycle = cycle;
		if ( step && FootstepCue is { } cue ) Audio.Play( SoundBank, cue, WorldPosition, FootstepVolume );
	}

	/// <summary>Start <paramref name="clip"/> as the current action (host). Null goes back to moving by gait.</summary>
	protected void Act( string clip )
	{
		ActionClip = clip;
		actionTime = 0;
		if ( clip is not null ) Play( clip, 1 );
	}

	/// <summary>Seconds since the current action started.</summary>
	protected float ActionTime => actionTime;

	/// <summary>Whether the current one-shot action has played through.</summary>
	protected bool ActionDone => ActionClip is null || Renderer.IsValid() && Renderer.Sequence.Name == ActionClip && actionTime >= Renderer.Sequence.Duration;

	/// <summary>Play <paramref name="cue"/> from its bank (or <paramref name="bank"/>) on every client, following the NPC.</summary>
	protected void Cue( string cue, string bank = null ) => PlayCue( bank ?? SoundBank, cue );

	[Rpc.Broadcast]
	void PlayCue( string bank, string cue ) => Audio.Play( bank, cue, WorldPosition, 1, GameObject );

	/// <summary>
	/// One run of effect <paramref name="name"/> on every client, at <paramref name="offset"/> from the NPC or from
	/// <paramref name="bone"/> (the models carry Effect_* bones for this), riding along or left behind.
	/// </summary>
	protected void Effect( string name, Vector3 offset = default, bool attach = false, string archive = null, string bone = null ) =>
		SpawnEffect( archive ?? EffectArchive, name, offset, attach, bone );

	/// <summary>The object a bone's effects hang off, or the NPC itself.</summary>
	GameObject Anchor( string bone ) => bone is not null && Renderer.IsValid() && Renderer.GetBoneObject( bone ) is { } b ? b : GameObject;

	[Rpc.Broadcast]
	void SpawnEffect( string archive, string name, Vector3 offset, bool attach, string bone )
	{
		var anchor = Anchor( bone );
		var parent = attach ? anchor : new GameObject( true, name ) { WorldPosition = anchor.WorldTransform.PointToWorld( offset ), WorldRotation = anchor.WorldRotation };
		var (root, seconds) = Effects.Spawn( archive, name, parent, true, EffectScale );
		if ( root is null )
		{
			if ( !attach ) parent.Destroy();
			return;
		}
		if ( attach ) root.LocalPosition += offset;
		// Plenty of the game's effects (omens, trails) run until its code stops them, so a one-shot gets a ceiling.
		(attach ? root : parent).AddComponent<TimedDestroy>().Seconds = MathF.Min( seconds, OneShotCeiling );
	}

	/// <summary>Longest a one-shot effect stays, in seconds; ones meant to last until an action ends should be held.</summary>
	protected const float OneShotCeiling = 2.5f;

	/// <summary>Stop every held effect (an interrupted action's omen or trail), on every client.</summary>
	[Rpc.Broadcast]
	protected void ReleaseHolds()
	{
		foreach ( var effect in heldEffects.Values ) if ( effect.IsValid() ) effect.Destroy();
		heldEffects.Clear();
	}

	/// <summary>Start or stop a looping effect that rides along (an engine trail, a charge glow) on every client.</summary>
	protected void Hold( string name, bool on, Vector3 offset = default, string bone = null ) => HoldEffect( EffectArchive, name, on, offset, bone );

	[Rpc.Broadcast]
	void HoldEffect( string archive, string name, bool on, Vector3 offset, string bone ) => HoldHere( name, on, offset, bone, archive );

	/// <summary>Like <see cref="Hold"/>, on this client only: for effects every client starts by itself (exhaust, eye glow).</summary>
	protected void HoldHere( string name, bool on, Vector3 offset = default, string bone = null, string archive = null )
	{
		archive ??= EffectArchive;
		var key = $"{name}@{bone}";
		if ( heldEffects.Remove( key, out var old ) && old.IsValid() ) old.Destroy();
		if ( !on ) return;
		var (root, _) = Effects.Spawn( archive, name, Anchor( bone ), false, EffectScale );
		if ( root is null ) return;
		root.LocalPosition += offset;
		heldEffects[key] = root;
	}

	/// <summary>Turn the body toward <paramref name="point"/> at the given rate (degrees per second).</summary>
	protected void Face( Vector3 point, float degreesPerSecond = 360 )
	{
		var direction = (point - WorldPosition).WithZ( 0 );
		if ( direction.IsNearlyZero() ) return;
		var facing = Rotation.LookAt( direction.Normal );
		var angle = WorldRotation.Distance( facing );
		var step = degreesPerSecond * Time.Delta;
		WorldRotation = angle <= step ? facing : Rotation.Slerp( WorldRotation, facing, step / angle );
	}

	protected static Vector3 Center( GameObject target ) => target.GetBounds().Center;

	/// <summary>
	/// A mortar's launch velocity: <paramref name="degrees"/> above the horizontal, fast enough to fall on <paramref name="to"/>
	/// under the scene's gravity; <paramref name="fallback"/> inches/s straight along that line when the target is too steep.
	/// </summary>
	protected Vector3 Lob( Vector3 from, Vector3 to, float degrees, float fallback )
	{
		float g = Scene.PhysicsWorld.Gravity.Length, angle = degrees.DegreeToRadian();
		var flat = (to - from).WithZ( 0 );
		float d = MathF.Max( flat.Length, 1 ), drop = d * MathF.Tan( angle ) - (to.z - from.z);
		float speed = drop > 1 ? MathF.Sqrt( g * d * d / (2 * MathF.Cos( angle ) * MathF.Cos( angle ) * drop) ) : fallback;
		return (flat.Normal * MathF.Cos( angle ) + Vector3.Up * MathF.Sin( angle )) * speed;
	}

	/// <summary>Hurt <paramref name="target"/> (or whatever damageable it belongs to).</summary>
	protected void Hit( GameObject target, float damage, string tag )
	{
		if ( target?.GetComponentInParent<Component.IDamageable>() is not { } victim ) return;
		var info = new DamageInfo( damage, GameObject, GameObject ) { Position = Center( target ), Origin = WorldPosition };
		info.Tags.Add( tag );
		victim.OnDamage( info );
	}

	/// <summary>The current target if it's still alive, hostile and within <paramref name="range"/> inches.</summary>
	protected GameObject Target( float range )
	{
		var target = Senses?.FindBestTarget();
		return target.IsValid() && IsLiveTarget( target ) && target.WorldPosition.Distance( WorldPosition ) <= range ? target : null;
	}

	protected override GameObject CreateRagdoll()
	{
		if ( BreakPieces.Count == 0 ) return base.CreateRagdoll();

		// Badniks burst into their authored pieces with the game's explosion, and are gone.
		Explode( Center( GameObject ) );
		foreach ( var path in BreakPieces )
		{
			var model = Model.Load( path );
			if ( model is null || model.IsError ) continue;
			var piece = new GameObject( false, "debris" ) { WorldTransform = WorldTransform };
			piece.Tags.Add( "debris" );
			piece.AddComponent<ModelRenderer>().Model = model;
			var bounds = model.Bounds;
			var collider = piece.AddComponent<SphereCollider>();
			collider.Center = bounds.Center;
			collider.Radius = MathF.Max( bounds.Size.Length * 0.3f, 2 );
			var body = piece.AddComponent<Rigidbody>();
			piece.AddComponent<TimedDestroy>().Seconds = Game.Random.Float( 2.5f, 3.5f );
			piece.Enabled = true;
			var outward = (WorldTransform.PointToWorld( bounds.Center ) - Center( GameObject )).Normal;
			body.Velocity = (outward + Vector3.Up + Vector3.Random * 0.4f).Normal * Game.Random.Float( 200, 400 );
			body.AngularVelocity = Vector3.Random * 20;
			piece.NetworkSpawn();
		}
		return null;
	}

	// Static, so it still reaches everyone after the badnik itself is gone.
	[Rpc.Broadcast]
	static void Explode( Vector3 position )
	{
		var go = new GameObject( true, "explosion" ) { WorldPosition = position };
		var (root, seconds) = Effects.Spawn( "ActionCommon", "ef_en_com_yh2_explosion", go, true );
		go.AddComponent<TimedDestroy>().Seconds = root is null ? 0 : seconds;
		Audio.Play( "EnemyCommon/52ENM_CMN.csb", "5002_explosion", position );
	}
}

/// <summary>Removes its object after a while: thrown debris, finished effects.</summary>
public sealed class TimedDestroy : Component
{
	[Property] public float Seconds { get; set; } = 3;
	TimeSince alive;

	protected override void OnStart() => alive = 0;

	protected override void OnUpdate()
	{
		if ( alive >= Seconds && !IsProxy ) GameObject.Destroy();
	}
}

/// <summary>Plays cues out of the game's .csb banks.</summary>
static class Audio
{
	public static GenerationsMount Mount => Sandbox.Mounting.Directory.Get( "sonicgenerations" ) as GenerationsMount;

	/// <summary>
	/// Plays <paramref name="cue"/> from <paramref name="bank"/> (archive/file.csb) at <paramref name="position"/>,
	/// optionally looping. Returns its handles, to stop a held loop with.
	/// </summary>
	public static SoundHandle[] Play( string bank, string cue, Vector3 position, float volume = 1, GameObject follow = null, bool looping = false )
	{
		int slash = bank?.LastIndexOf( '/' ) ?? -1; // the archive can be nested (voices/English/SonicVoice)
		if ( slash <= 0 || cue is null ) return [];
		var node = HedgehogEngine.SoundBank.Get( Mount, bank[..slash], bank[(slash + 1)..] )?.Cue( cue );
		if ( node is null ) return [];
		var handles = new List<SoundHandle>();
		foreach ( var (sound, level) in node.Pick( volume, looping ) )
		{
			var handle = Sound.PlayFile( sound, level );
			if ( !handle.IsValid() ) continue;
			handles.Add( handle );
			handle.Position = position;
			handle.Distance = 2500;
			if ( follow.IsValid() )
			{
				handle.Parent = follow;
				handle.FollowParent = true;
			}
		}
		return [.. handles];
	}
}

/// <summary>Spawns the game's .gte effects outside a stage.</summary>
static class Effects
{
	public static (GameObject Root, float Seconds) Spawn( string archive, string name, GameObject parent, bool oneShot, float scale = 1 )
	{
		var mount = Audio.Mount;
		if ( mount is null ) return default;
		return Glitter.Spawn( mount, mount.FindArchive( archive ?? "ActionCommon" ) ?? mount.FindArchive( "ActionCommon" ), name, parent, scale, Color.White, oneShot );
	}
}
