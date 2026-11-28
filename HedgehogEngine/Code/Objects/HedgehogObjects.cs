using Sandbox.Mounting;
using Sandbox.Npcs;
using System;

namespace HedgehogEngine;

/// <summary>
/// A spawnable stage object (spring, dash panel...): its model, the clip it plays when used, and for launchers the way
/// they send you on the model (yaw, 0 = +x). Those are the set data's: placed in the stages, dash panels send you along
/// their +x (Hedgehog +Z), dash rings and jump panels along their -x.
/// </summary>
internal sealed record ObjectDefinition( string Name, string Title, string Archive, string Model, string Clip = null, float? Heading = null )
{
	// A property, not a static field: hotload keeps static values, so a field would hold the table from before an edit.
	public static ObjectDefinition[] All =>
	[
		new( "spring", "Spring", "cmn200", "cmn_obj_springred_HD", "cmn_obj_springred_HD" ),
		new( "widespring", "Wide Spring", "cmn200", "cmn_obj_widespring_HD", "cmn_obj_widespring_HD" ),
		new( "classicspring", "Classic Spring (Red)", "cmn100", "cmn_obj_c_springR_HD", "cmn_obj_c_spring_HD" ),
		new( "classicspringyellow", "Classic Spring (Yellow)", "cmn100", "cmn_obj_c_springY_HD", "cmn_obj_c_spring_HD" ),
		new( "dashpanel", "Dash Panel", "cmn200", "cmn_obj_dashpanel_HD", Heading: 0 ), // out at the flared end
		new( "classicdashpanel", "Classic Dash Panel", "cmn100", "cmn_obj_c_dashpanel_HD", "cmn_obj_c_dashpanel_HD", 0 ),
		new( "dashring", "Dash Ring", "cmn200", "cmn_obj_dashring_HD", Heading: 180 ),
		new( "rainbowring", "Rainbow Ring", "cmn200", "cmn_obj_rainbowring_HD", Heading: 180 ),
		new( "jumppanel", "Jump Panel", "cmn200", "cmn_obj_jumppanel30M_HD", Heading: 180 ), // the ramp rises toward -x
		new( "jumppanellarge", "Jump Panel (Large)", "cmn200", "cmn_obj_jumppanel30L_HD", Heading: 180 ),
		new( "jumppanelsmall", "Jump Panel (Small)", "cmn200", "cmn_obj_jumppanel30S_HD", Heading: 180 ),
		new( "jumppanel15", "Jump Panel (15°)", "cmn200", "cmn_obj_jumppanel15S_HD", Heading: 180 ),
		new( "classicjumppanel", "Classic Jump Panel", "cmn100", "cmn_obj_c_jumppanel_HD", "cmn_obj_c_jumppanel_HD", 180 ),
		new( "ring", "Ring", "cmn200", "cmn_obj_ring_HD" ),
		new( "superring", "Super Ring", "cmn200", "cmn_obj_superring_HD" ),
		new( "balloonred", "Balloon (Red)", "ActionCommon", "cmn_obj_balloonR_HD" ),
		new( "balloonblue", "Balloon (Blue)", "ActionCommon", "cmn_obj_balloonB_HD" ),
		new( "balloongreen", "Balloon (Green)", "ActionCommon", "cmn_obj_balloonG_HD" ),
		new( "balloonyellow", "Balloon (Yellow)", "ActionCommon", "cmn_obj_balloonY_HD" ),
		new( "itembox", "Item Box", "cmn100", "cmn_obj_c_itembox_HD" ),
	];

	/// <summary>Adds a prefab for every object whose model this install has.</summary>
	public static void Mount( GenerationsMount host, MountContext context )
	{
		foreach ( var item in All )
		{
			if ( host.FindArchive( item.Archive )?.Names.Contains( item.Model + ".model" ) != true ) continue;
			var loader = new ObjectPrefabLoader( item );
			loader.Tags.Add( "item" ); // the spawn menu's Entities tab, as HL2's pickups
			context.Add( ResourceType.PrefabFile, $"entities/objects/{item.Name}.prefab", loader );
		}
	}
}

/// <summary>Builds an object's prefab: its model, a trigger the size of it, and its behaviour.</summary>
internal sealed class ObjectPrefabLoader( ObjectDefinition definition ) : ResourceLoader<GenerationsMount>
{
	PrefabFile prefab;

	protected override object Load()
	{
		var modelPath = $"mount://{Host.Ident}/{definition.Archive}/{definition.Model}.vmdl";
		var builder = new PrefabBuilder().WithName( Path )
			.WithMetadata( "Title", definition.Title )
			.WithMetadata( "Group", Host.Title )
			.WithMetadata( "PreviewModel", modelPath );

		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			var root = new GameObject( true, definition.Title );
			root.NetworkMode = NetworkMode.Object;

			// Static models (one bone, no clips) only draw through a plain renderer. On a child, so a ring spins in place.
			var model = Model.Load( modelPath );
			var holder = new GameObject( root, true, "Model" );
			// The spawn menu turns what it spawns to face the player, a quarter turn more when the model is longer across x
			// than y: turned to match, a panel's arrows (and its push) point away from whoever spawned it.
			if ( definition.Heading is { } heading )
				holder.LocalRotation = Rotation.FromYaw( (model.Bounds.Size.x > model.Bounds.Size.y ? 90 : 180) - heading );
			ModelRenderer renderer = definition.Clip is null ? holder.AddComponent<ModelRenderer>() : holder.AddComponent<SkinnedModelRenderer>();
			renderer.Model = model;
			if ( renderer is SkinnedModelRenderer skinned ) skinned.UseAnimGraph = false;

			// Thick enough on every side that a player at dash speed (50 m/s is ~30 units a tick) can't step over it.
			var bounds = model.Bounds.Transform( holder.LocalTransform );
			var trigger = root.AddComponent<BoxCollider>();
			trigger.IsTrigger = true;
			trigger.Center = bounds.Center + Vector3.Up * MathF.Max( 0, 20 - bounds.Size.z / 2 );
			trigger.Scale = new Vector3( MathF.Max( bounds.Size.x, 40 ), MathF.Max( bounds.Size.y, 40 ), MathF.Max( bounds.Size.z, 40 ) ) + 6;

			// Frozen where it's put, like a placed prop, until the physgun takes it (grabbing unfreezes). Its shape is only
			// for the physgun: nocollide_props collides with nothing, so only unfiltered traces (the physgun's) find it, and
			// with no gravity and heavy damping a released one comes to rest where it's let go instead of falling through
			// the world it can't touch.
			var body = root.AddComponent<Rigidbody>();
			body.MotionEnabled = false;
			body.Gravity = false;
			body.LinearDamping = 8;
			body.AngularDamping = 8;
			var grab = new GameObject( holder, true, "Grab" );
			grab.Tags.Add( "nocollide_props" );
			var shape = grab.AddComponent<BoxCollider>();
			shape.Center = model.Bounds.Center;
			shape.Scale = model.Bounds.Size;

			// Scrolling belts, flipping arrows: its materials' .uv-anim and .pt-anim.
			root.AddComponent<MaterialAnimator>().Archive = definition.Archive;

			HedgehogObject behaviour = definition.Name switch
			{
				"spring" => root.AddComponent<Spring>(),
				"widespring" => root.AddComponent<Spring>().With( s => { s.FirstSpeed = 38; s.Cue = "4002_wspring"; s.Wave = "ef_ob_com_yh1_springwide_wave"; } ),
				"classicspring" => root.AddComponent<Spring>().With( s => { s.FirstSpeed = 30; s.KeepVelocityDistance = 0; s.OutOfControl = 0.4f; s.Cue = "4001_spring_cl"; s.Wave = null; } ),
				"classicspringyellow" => root.AddComponent<Spring>().With( s => { s.FirstSpeed = 22; s.KeepVelocityDistance = 0; s.OutOfControl = 0.4f; s.Cue = "4001_spring_cl"; s.Wave = null; } ),
				"dashpanel" => root.AddComponent<DashPanel>(),
				"classicdashpanel" => root.AddComponent<DashPanel>().With( d => { d.Speed = 45; d.OutOfControl = 0.25f; d.Cue = "4001_booster_cl"; d.Flash = null; } ),
				"dashring" => root.AddComponent<DashRing>(),
				"rainbowring" => root.AddComponent<DashRing>().With( d => { d.FirstSpeed = 40; d.OutOfControl = 0.71f; d.Cue = "4002_rainbowring"; d.Burst = "ef_ob_com_yh1_rainbow_ringboost"; } ),
				"jumppanel" or "jumppanellarge" or "jumppanelsmall" => root.AddComponent<JumpPanel>(),
				"jumppanel15" => root.AddComponent<JumpPanel>().With( j => j.Angle = 15 ),
				"classicjumppanel" => root.AddComponent<JumpPanel>().With( j => { j.ImpulseSpeed = 21; j.Angle = 44; j.OutOfControl = 0.91f; j.Cue = "4001_jumpboard01"; } ),
				"ring" => root.AddComponent<Ring>(),
				"superring" => root.AddComponent<Ring>().With( r => { r.Cue = "4002_superring"; r.Sparkle = "ef_ch_sns_yh1_ringget_s"; } ),
				"balloonred" => root.AddComponent<Balloon>().With( b => b.Pop = "ef_ob_com_yh1_balloon_red" ),
				"balloonblue" => root.AddComponent<Balloon>().With( b => b.Pop = "ef_ob_com_yh1_balloon_blue" ),
				"balloongreen" => root.AddComponent<Balloon>().With( b => b.Pop = "ef_ob_com_yh1_balloon_green" ),
				"balloonyellow" => root.AddComponent<Balloon>().With( b => b.Pop = "ef_ob_com_yh1_balloon_yello" ),
				"itembox" => root.AddComponent<ItemBox>(),
				_ => throw new InvalidOperationException( $"No behaviour for {definition.Name}." ),
			};
			behaviour.Renderer = renderer;
			behaviour.Clip = definition.Clip;
			behaviour.Heading = definition.Heading ?? 0;
			behaviour.EffectArchive = definition.Archive;
		}

		return prefab = builder.Create();
	}

	protected override void Shutdown()
	{
		PrefabBuilder.Destroy( prefab );
		prefab = null;
		base.Shutdown();
	}
}

static class ObjectExtensions
{
	public static T With<T>( this T component, Action<T> set ) where T : Component
	{
		set( component );
		return component;
	}
}

/// <summary>
/// A stage object things set off by touching: players, characters and props alike. Values are the game's, from the
/// stages' set data (in metres and seconds); sounds are 40OBJ_CMN_PAM's (4002_* modern, 4001_* classic).
/// </summary>
public abstract class HedgehogObject : Component, Component.ITriggerListener
{
	protected const float M = ModelLoader.Scale;
	protected const string Bank = "cmn200/40OBJ_CMN_PAM.csb";

	[Property] public ModelRenderer Renderer { get; set; }
	/// <summary>The clip it plays when used (a spring's bounce), if it has one.</summary>
	[Property] public string Clip { get; set; }
	[Property] public string EffectArchive { get; set; } = "cmn200";
	/// <summary>The way its arrows point on its model (yaw, 0 = the model's +x).</summary>
	[Property] public float Heading { get; set; }

	/// <summary>The way its arrows point, in the world.</summary>
	protected Vector3 Arrows => ((Renderer.IsValid() ? Renderer.WorldRotation : WorldRotation) * Rotation.FromYaw( Heading )).Forward;

	readonly Dictionary<GameObject, TimeSince> recent = new();

	void ITriggerListener.OnTriggerEnter( Collider other )
	{
		var who = other.GameObject.Root;
		if ( who == GameObject.Root || other.IsTrigger ) return;
		if ( recent.TryGetValue( who, out var since ) && since < 0.3f ) return; // one use per touch, however many colliders
		var player = who.Components.Get<PlayerController>( FindMode.EverythingInSelfAndDescendants );
		var npc = player is null ? who.Components.Get<BaseNpc>( FindMode.EverythingInSelfAndDescendants ) : null;
		var body = player?.Body ?? who.Components.Get<Rigidbody>( FindMode.EverythingInSelfAndDescendants );
		if ( player is null && npc is null && body?.MotionEnabled != true ) return; // frozen props and placed objects stay put
		if ( player is null && npc is null && body is null ) return;
		recent[who] = 0;
		Touched( new Toucher( who, player, npc, body ) );
	}

	protected readonly record struct Toucher( GameObject Root, PlayerController Player, BaseNpc Npc, Rigidbody Body )
	{
		/// <summary>Whether this machine moves it (its owner, or the host for characters and props).</summary>
		public bool Ours => Player is not null ? !Player.IsProxy : Npc is not null ? !Npc.IsProxy : Body is not null && !Body.IsProxy;
		public Vector3 Velocity => Body.IsValid() ? Body.Velocity : Vector3.Zero;
	}

	protected abstract void Touched( Toucher who );

	/// <summary>
	/// Sends it off at <paramref name="velocity"/> (inches/s), keeping that velocity for <paramref name="keepDistance"/>
	/// metres or, with no distance, <paramref name="keepSeconds"/>; it's off the ground for <paramref name="outOfControl"/>.
	/// </summary>
	/// <paramref name="grounded"/> keeps it running along the ground instead (a dash panel): only its speed across is held.
	protected static void Launch( Toucher who, Vector3 velocity, float keepDistance, float keepSeconds, float outOfControl, bool grounded = false )
	{
		if ( !who.Ours ) return;
		if ( who.Npc is not null ) who.Npc.Launch( velocity );
		else if ( who.Body.IsValid() ) who.Body.Velocity = velocity;
		if ( !grounded ) who.Player?.PreventGrounding( MathF.Max( outOfControl, 0.1f ) );
		if ( keepDistance > 0 || keepSeconds > 0 )
			who.Root.GetOrAddComponent<KeptVelocity>().Begin( velocity, keepDistance * M, keepSeconds, grounded );
	}

	protected void Cue( string cue )
	{
		if ( cue is not null ) Audio.Play( Bank, cue, WorldPosition );
	}

	protected void Effect( string name, Vector3? at = null )
	{
		if ( name is null ) return;
		var go = new GameObject( true, name ) { WorldPosition = at ?? WorldPosition, WorldRotation = WorldRotation };
		go.Flags |= GameObjectFlags.NotNetworked;
		var (root, seconds) = Effects.Spawn( EffectArchive, name, go, true );
		go.AddComponent<TimedDestroy>().Seconds = root is null ? 0 : seconds;
	}

	protected void PlayClip()
	{
		if ( Renderer is not SkinnedModelRenderer skinned || !skinned.IsValid() || Clip is null ) return;
		skinned.Sequence.Name = Clip;
		skinned.Sequence.Looping = false;
		skinned.Sequence.Time = 0;
	}

	/// <summary>Shown and touchable, or popped/collected for now.</summary>
	protected void Show( bool shown )
	{
		if ( Renderer.IsValid() ) Renderer.Enabled = shown;
		foreach ( var collider in Components.GetAll<Collider>() ) collider.Enabled = shown;
	}

	/// <summary>
	/// Used up: gone for good, or (placed in a stage, as the game's balloons and some rings are) back after
	/// <paramref name="seconds"/>.
	/// </summary>
	protected async void Vanish( float seconds )
	{
		Show( false );
		if ( seconds <= 0 )
		{
			if ( !IsProxy ) GameObject.Destroy();
			return;
		}
		await Task.DelaySeconds( seconds );
		if ( IsValid ) Show( true );
	}
}

/// <summary>Holds a launched thing's velocity for a distance (or a time), as the game's KeepVelocityDistance does.</summary>
public sealed class KeptVelocity : Component
{
	Vector3 velocity, last;
	float remaining, seconds;
	bool byDistance, grounded;
	TimeSince started;
	PlayerController braked;
	float brakePower;

	public void Begin( Vector3 velocity, float distance, float keepSeconds, bool grounded = false )
	{
		this.velocity = velocity;
		this.grounded = grounded;
		byDistance = distance > 0;
		remaining = distance;
		// By distance, with time as a backstop in case it hits something on the way.
		seconds = byDistance ? distance / MathF.Max( velocity.Length, 1 ) * 1.5f + 0.1f : keepSeconds;
		last = WorldPosition;
		started = 0;

		// Held along the ground, a player's feet would brake against it (they grip whenever you outrun your input),
		// taking a tenth off every tick: off until it lets go.
		if ( grounded && !braked.IsValid() && Components.Get<PlayerController>( FindMode.EverythingInSelfAndDescendants ) is { } player )
		{
			braked = player;
			brakePower = player.BrakePower;
			player.BrakePower = 0;
		}
	}

	protected override void OnDestroy()
	{
		if ( braked.IsValid() ) braked.BrakePower = brakePower;
	}

	protected override void OnFixedUpdate()
	{
		remaining -= WorldPosition.Distance( last );
		last = WorldPosition;
		if ( started > seconds || byDistance && remaining <= 0 ) { Destroy(); return; }
		var body = Components.Get<Rigidbody>( FindMode.EverythingInSelfAndDescendants );
		if ( body.IsValid() ) body.Velocity = grounded ? velocity.WithZ( body.Velocity.z ) : velocity;
		if ( !grounded ) Components.Get<PlayerController>( FindMode.EverythingInSelfAndDescendants )?.PreventGrounding( 0.1f );
	}
}

/// <summary>Spring: sends what lands on it off along its up axis at FirstSpeed, held for KeepVelocityDistance.</summary>
[Title( "Spring" ), Category( "Sonic Generations" ), Icon( "keyboard_double_arrow_up" )]
public sealed class Spring : HedgehogObject
{
	[Property] public float FirstSpeed { get; set; } = 17f;           // m/s (Spring set data)
	[Property] public float KeepVelocityDistance { get; set; } = 5f;  // m
	[Property] public float OutOfControl { get; set; } = 0.25f;       // s
	[Property] public string Cue { get; set; } = "4002_spring_ge";
	[Property] public string Wave { get; set; } = "ef_ob_com_yh1_spring_wave";

	protected override void Touched( Toucher who )
	{
		Launch( who, WorldRotation.Up * FirstSpeed * M, KeepVelocityDistance, 0, OutOfControl );
		PlayClip();
		Cue( Cue );
		Effect( Wave );
	}
}

/// <summary>
/// Dash panel: sends what crosses it along the panel, held while it's out of control. At Speed, or (not ConstantSpeed)
/// at its own speed kept between SpeedMin and SpeedMax: the set data's IsConstantStartVelocity.
/// </summary>
[Title( "Dash Panel" ), Category( "Sonic Generations" ), Icon( "fast_forward" )]
public sealed class DashPanel : HedgehogObject
{
	[Property] public bool ConstantSpeed { get; set; } = true;
	[Property] public float Speed { get; set; } = 90f;          // m/s (DashPanel set data)
	[Property] public float SpeedMin { get; set; } = 30f;       // m/s
	[Property] public float SpeedMax { get; set; } = 60f;       // m/s
	[Property] public float OutOfControl { get; set; } = 1.1f;  // s
	[Property] public string Cue { get; set; } = "4002_booster_ge";
	[Property] public string Flash { get; set; } = "ef_ob_com_yh1_dashpanel1";

	protected override void Touched( Toucher who )
	{
		float speed = ConstantSpeed ? Speed : Math.Clamp( who.Velocity.WithZ( 0 ).Length / M, SpeedMin, SpeedMax );
		Launch( who, Arrows * speed * M + Vector3.Up * MathF.Max( who.Velocity.z, 0 ), 0, OutOfControl, OutOfControl, grounded: true );
		PlayClip();
		Cue( Cue );
		Effect( Flash );
	}
}

/// <summary>Dash ring (or rainbow ring): sends what flies through it out its far side at FirstSpeed.</summary>
[Title( "Dash Ring" ), Category( "Sonic Generations" ), Icon( "radio_button_unchecked" )]
public sealed class DashRing : HedgehogObject
{
	[Property] public float FirstSpeed { get; set; } = 50f;          // m/s (DashRing set data)
	[Property] public float KeepVelocityDistance { get; set; } = 5f; // m
	[Property] public float OutOfControl { get; set; } = 1f;         // s
	[Property] public string Cue { get; set; } = "4002_rbooster";
	[Property] public string Burst { get; set; } = "ef_ob_com_yh1_ringboost";

	protected override void Touched( Toucher who )
	{
		Launch( who, Arrows * FirstSpeed * M, KeepVelocityDistance, 0, OutOfControl );
		Cue( Cue );
		Effect( Burst );
	}
}

/// <summary>Jump panel: throws what runs onto it forward and up at Angle, at ImpulseSpeed.</summary>
[Title( "Jump Panel" ), Category( "Sonic Generations" ), Icon( "trending_up" )]
public sealed class JumpPanel : HedgehogObject
{
	[Property] public float ImpulseSpeed { get; set; } = 44f;   // m/s (JumpBoard set data, ImpulseSpeedOnNormal)
	[Property] public float Angle { get; set; } = 30f;          // degrees (the 30° panel)
	[Property] public float OutOfControl { get; set; } = 1.1f;  // s
	[Property] public string Cue { get; set; } = "4002_jumpboard01";

	protected override void Touched( Toucher who )
	{
		float a = Angle.DegreeToRadian();
		var direction = Arrows * MathF.Cos( a ) + WorldRotation.Up * MathF.Sin( a );
		Launch( who, direction * ImpulseSpeed * M, 0, 0, OutOfControl );
		PlayClip();
		Cue( Cue );
	}
}

/// <summary>Ring (or super ring): spins until a player runs through it, then sparkles and is gone.</summary>
[Title( "Ring" ), Category( "Sonic Generations" ), Icon( "trip_origin" )]
public sealed class Ring : HedgehogObject
{
	[Property] public string Cue { get; set; } = "4002_ring";
	[Property] public string Sparkle { get; set; } = "ef_ch_sns_yh1_ringget";
	[Property] public float SpinSpeed { get; set; } = 360f; // degrees/s
	/// <summary>Seconds until it's back once collected; 0 for never (the set data's IsReset and ResetTime).</summary>
	[Property] public float ResetTime { get; set; }

	protected override void OnUpdate()
	{
		if ( Renderer.IsValid() ) Renderer.LocalRotation = Rotation.FromYaw( Time.Now * SpinSpeed % 360 );
	}

	protected override void Touched( Toucher who )
	{
		if ( who.Player is null ) return; // rings are the player's
		Cue( Cue );
		Effect( Sparkle, Renderer.IsValid() ? Renderer.Bounds.Center : WorldPosition );
		Vanish( ResetTime );
	}
}

/// <summary>
/// Balloon: pops when touched, bouncing what touched it up at UpSpeed and on at its own speed across, kept between
/// SpeedMin and SpeedMax. Gone, or back after ReviveTime.
/// </summary>
[Title( "Balloon" ), Category( "Sonic Generations" ), Icon( "bubble_chart" )]
public sealed class Balloon : HedgehogObject
{
	[Property] public float UpSpeed { get; set; } = 17.7f;   // m/s (Balloon set data)
	[Property] public float SpeedMin { get; set; } = 5f;     // m/s across
	[Property] public float SpeedMax { get; set; } = 20f;    // m/s
	/// <summary>Seconds until it's back; 0 for never (spawned ones), the set data's 5 or so for placed ones.</summary>
	[Property] public float ReviveTime { get; set; }
	[Property] public string Pop { get; set; } = "ef_ob_com_yh1_balloon_red";

	protected override void Touched( Toucher who )
	{
		if ( Renderer.IsValid() && !Renderer.Enabled ) return; // popped, until it's back
		var across = who.Velocity.WithZ( 0 );
		float speed = Math.Clamp( across.Length / M, SpeedMin, SpeedMax );
		across = across.Length > 1 ? across.Normal : who.Root.WorldRotation.Forward.WithZ( 0 ).Normal;
		Launch( who, across * speed * M + Vector3.Up * UpSpeed * M, 0, 0, 0.3f );
		Cue( "4002_balloon_pop" );
		Effect( Pop, Renderer.IsValid() ? Renderer.Bounds.Center : WorldPosition );
		Vanish( ReviveTime );
	}
}

/// <summary>
/// Classic item box: breaks open when touched or shot, and its item pops out (LaunchSpeed up under Gravity) and is
/// taken. Items are the box's monitors: ten rings, a 1-up, invincibility, speed shoes and the three shields.
/// </summary>
[Title( "Item Box" ), Category( "Sonic Generations" ), Icon( "inventory_2" )]
public sealed class ItemBox : HedgehogObject, Component.IDamageable
{
	public enum Items { Random, Rings, OneUp, Invincible, SpeedShoes, AquaShield, FlameShield, ThunderShield, Skateboard }

	[Property, Sync] public Items Item { get; set; } = Items.Random;

	/// <summary>
	/// The item a placed box holds, from the set data's ItemType: the index into the exe's item model table (ring10, 1up,
	/// speed, muteki, skateboard, two unused, flame, aqua, thunder).
	/// </summary>
	public static Items FromSetType( int type ) => type switch
	{
		1 => Items.Rings,
		2 => Items.OneUp,
		3 => Items.SpeedShoes,
		4 => Items.Invincible,
		5 => Items.Skateboard,
		8 => Items.FlameShield,
		9 => Items.AquaShield,
		10 => Items.ThunderShield,
		_ => Items.Random,
	};

	[Property] public float LaunchSpeed { get; set; } = 7.8f; // m/s (ClassicItemBox set data)
	[Property] public float Gravity { get; set; } = 40f;      // m/s²

	bool broken;

	string ItemModel => $"mount://sonicgenerations/cmn100/cmn_obj_c_item_{Item switch
	{
		Items.Rings => "ring10",
		Items.OneUp => "1up",
		Items.Invincible => "muteki",
		Items.SpeedShoes => "speed",
		Items.AquaShield => "aqua",
		Items.FlameShield => "flame",
		Items.Skateboard => "skateboard",
		_ => "thunder",
	}}_HD.vmdl";

	protected override void OnStart()
	{
		if ( !IsProxy && Item == Items.Random ) Item = (Items)Game.Random.Int( 1, 7 );
		// Its item shows in the screen, at the box's item point.
		var screen = new GameObject( Renderer.GameObject, true, "Item" ) { LocalPosition = Renderer.Model.Bones.GetBone( "point_item" )?.LocalTransform.Position ?? Vector3.Up * 18.7f };
		screen.Flags |= GameObjectFlags.NotNetworked;
		screen.AddComponent<ModelRenderer>().Model = Model.Load( ItemModel );
	}

	protected override void Touched( Toucher who )
	{
		if ( who.Player is not null || who.Npc is not null ) Break();
	}

	void IDamageable.OnDamage( in DamageInfo damage ) => Break();

	void Break()
	{
		if ( broken ) return;
		broken = true;
		var center = Renderer.IsValid() ? Renderer.Bounds.Center : WorldPosition;
		Effect( "ef_ob_com_yh1_cla_itemboxbreak", center );
		Cue( "4001_wbox_break" );
		Cue( Item switch { Items.Rings => "4001_ring", Items.OneUp => "4001_1up", _ => null } );

		// The item pops up out of the screen, slows and is gone.
		var icon = new GameObject( true, "item" ) { WorldPosition = Renderer.GameObject.WorldTransform.PointToWorld( Vector3.Up * 18.7f ), WorldRotation = Renderer.WorldRotation };
		icon.Flags |= GameObjectFlags.NotNetworked;
		icon.AddComponent<ModelRenderer>().Model = Model.Load( ItemModel );
		icon.AddComponent<RisingItem>().Begin( LaunchSpeed * M, Gravity * M );
		Show( false );
		if ( !IsProxy ) GameObject.Destroy();
	}
}

/// <summary>An item box's item screen: rises at a speed, slows under gravity, and goes when it stops.</summary>
public sealed class RisingItem : Component
{
	float speed, gravity;

	public void Begin( float speed, float gravity )
	{
		this.speed = speed;
		this.gravity = gravity;
	}

	protected override void OnUpdate()
	{
		WorldPosition += Vector3.Up * speed * Time.Delta;
		speed -= gravity * Time.Delta;
		if ( speed <= -gravity * 0.1f ) GameObject.Destroy();
	}
}
