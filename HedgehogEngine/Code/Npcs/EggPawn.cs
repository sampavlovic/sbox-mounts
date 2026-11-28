using Sandbox.Npcs;
using System;

namespace HedgehogEngine;

/// <summary>
/// Egg Pawn: one common body, kitted out as one of the game's pawn types, each with its own motion set and gear.
/// Seaside Hill's punch (epn), lance (epl), gun (epg) and shield (eps) pawns and Planet Wisp's pickaxe pawn (eppla).
/// Idles in its placed pose, spots its target, and fights the way its type does. A random type and costume unless set.
/// Ranges and timings are EnemyPawnPla3D set data where the game has them.
/// </summary>
[Title( "Egg Pawn" ), Category( "Sonic Generations" ), Icon( "smart_toy" )]
public sealed class EggPawn : HedgehogNpc
{
	public enum Kinds { Random, Punch, Lance, Gun, Shield, Pickaxe }
	public enum Poses { Patrol, Stand, Sit, Work }

	/// <summary>Which pawn it is; Random picks one when it spawns.</summary>
	[Property] public Kinds Kind { get; set; } = Kinds.Random;
	/// <summary>What it does until it spots someone (FirstState). The stand/sit/work poses are the pickaxe pawn's.</summary>
	[Property] public Poses Pose { get; set; } = Poses.Patrol;
	[Property] public float AttackRange { get; set; } = 3.5f;      // m: swing or bash from here
	[Property] public float FarAttackRange { get; set; } = 15f;    // m: shoot or throw from here
	[Property] public float ChargeTime { get; set; } = 0.5f;
	[Property] public float PickChargeTime { get; set; } = 0.3f;
	[Property] public float PickDistance { get; set; } = 15f;      // m the pickaxe flies out
	[Property] public float PickThrowTime { get; set; } = 2f;      // s out and back
	[Property] public float WaitTime { get; set; } = 3f;

	/// <summary>The type it turned out as (synced, so everyone dresses it the same).</summary>
	[Sync( SyncFlags.FromHost )] public Kinds Type { get; set; }
	/// <summary>Costume variant: Planet Wisp's two helmet paint jobs, and its tinted body plastic.</summary>
	[Sync( SyncFlags.FromHost )] public int Costume { get; set; }
	/// <summary>Whether the pickaxe is in its hand (it isn't while thrown).</summary>
	[Sync( SyncFlags.FromHost )] public bool Armed { get; set; } = true;

	enum State { Wait, Walk, Seek, Chase, WindUp, Attack, Recover, Taunt, ThrowWindUp, Throwing, Catch, Guard, Stagger }
	State state;
	GameObject target, weapon, thrown;
	Vector3 home;
	TimeSince inState;
	bool hit;
	(string Clip, float From)[] gaits = [("epn_idle_loop", 0), ("epn_walk_loop", 0.15f)];

	string P => Type switch { Kinds.Lance => "epl", Kinds.Gun => "epg", Kinds.Shield => "eps", Kinds.Pickaxe => "eppla", _ => "epn" };

	protected override string DefaultSoundBank => "EnemyEPawnCommon/52ENM_EPN.csb";
	protected override string DefaultEffectArchive => "EnemyEPawnSSH";
	protected override (string Clip, float From)[] Gaits => gaits;
	protected override string FootstepCue => "5142_footstep"; // walk timelines time these; this covers clips without one

	/// <summary>It walks at the pace its walk cycle's feet cover.</summary>
	float WalkSpeed => ClipSpeeds.Get( Renderer?.Model, $"{P}_walk_loop" ) ?? 1f;

	protected override void OnStart()
	{
		Faction = Factions.Enemy;
		EffectScale = 0.5f; // the enemy base spawns effects at half its scale (seen in the Moto Bug's code, same base field)
		home = WorldPosition;
		if ( !IsProxy )
		{
			Type = Kind != Kinds.Random ? Kind : Game.Random.FromArray( new[] { Kinds.Punch, Kinds.Lance, Kinds.Gun, Kinds.Shield, Kinds.Pickaxe } );
			Costume = Game.Random.Int( 0, 1 );
		}
		base.OnStart();
		gaits = [($"{P}_idle_loop", 0), ($"{P}_walk_loop", 0.15f)];
		Dress();
		if ( !IsProxy ) EnterIdle();
	}

	// Its type's gear on the bones the game hangs it from, and its costume.
	void Dress()
	{
		switch ( Type )
		{
			case Kinds.Gun: weapon = Attach( "Weapon_R", "EnemyEPawnSSH/Gun" ); break;
			case Kinds.Lance: weapon = Attach( "Weapon_R", "EnemyEPawnSSH/lance" ); break;
			case Kinds.Shield: weapon = Attach( "Weapon_L", "EnemyEPawnSSH/shieldN" ); break;
			case Kinds.Pickaxe:
				weapon = Attach( "Weapon_R", "EnemyEPawnPLA/enm_pawn_pla_Weapon_R" );
				var helmet = Attach( "Head", "EnemyEPawnPLA/enm_pawn_pla_Head" );
				if ( Costume == 1 && helmet?.GetComponent<ModelRenderer>() is { } hat )
					hat.MaterialOverride = Material.Load( "mount://sonicgenerations/EnemyEPawnPLA/enm_eggpawn_placos2.vmat" );
				break;
		}
		// Planet Wisp's pawns wear its tinted body plastic.
		if ( (Type == Kinds.Pickaxe || Costume == 1) && Renderer.IsValid() )
			for ( int i = 0; i < Renderer.Materials.Count; i++ )
				if ( Renderer.Materials.GetOriginal( i )?.Name?.Contains( "body_plastic" ) == true )
					Renderer.Materials.SetOverride( i, Material.Load( "mount://sonicgenerations/EnemyEPawnPLA/enm_eggpawn_body_plastic.vmat" ) );
	}

	GameObject Attach( string bone, string model )
	{
		if ( Renderer?.GetBoneObject( bone ) is not { } parent ) return null;
		var go = new GameObject( parent, true, model );
		go.Flags |= GameObjectFlags.NotNetworked;
		go.AddComponent<ModelRenderer>().Model = Model.Load( $"mount://sonicgenerations/{model}.vmdl" );
		return go;
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( weapon.IsValid() && Type == Kinds.Pickaxe ) weapon.Enabled = Armed;
	}

	void Enter( State next, string clip )
	{
		if ( state != next ) ReleaseHolds(); // an action's omen and trail end with it
		state = next;
		inState = 0;
		Act( clip );
	}

	// Its placed pose's loop, or a look round before the next leg of its beat.
	void EnterIdle() => Enter( State.Wait, Type != Kinds.Pickaxe ? null : Pose switch
	{
		Poses.Stand => "eppla_stg_stand_loop",
		Poses.Sit => "eppla_stg_sit_loop",
		Poses.Work => "eppla_stg_work_loop",
		_ => null,
	} );

	// How close it gets before striking: the punch and lance strike where they stand, so it's their arm's or lance's reach.
	// ponytail: measured off the models, not read from the game's Judge state.
	float Reach => Type switch { Kinds.Punch => 1.4f, Kinds.Lance => 2.4f, _ => AttackRange };

	string Look => Type == Kinds.Gun ? null : $"{P}_look0{Game.Random.Int( 0, 1 )}";

	protected override void Think()
	{
		if ( state is State.Wait or State.Walk && Target( Senses?.SightRange ?? 1000 ) is { } spotted )
		{
			target = spotted;
			Movement?.Stop();
			Enter( State.Seek, $"{P}_seek" ); // its timeline has the seek beeps
		}

		switch ( state )
		{
			case State.Wait:
				if ( Type == Kinds.Pickaxe && Pose != Poses.Patrol ) break;
				if ( ActionDone && ActionClip is not null ) Act( null );
				if ( inState < WaitTime ) break;
				Movement?.MoveTo( home + Vector3.Random.WithZ( 0 ).Normal * Game.Random.Float( 2, 6 ) * M, 10, WalkSpeed * M );
				Enter( State.Walk, null );
				break;

			case State.Walk:
				if ( inState > 0.5f && Speed < 0.05f || inState > 8 ) Enter( State.Wait, Look );
				break;

			case State.Seek:
				if ( target.IsValid() ) Face( target.WorldPosition, 200 );
				if ( ActionDone ) Enter( State.Chase, null );
				break;

			case State.Chase:
				Chase();
				break;

			case State.WindUp:
				if ( target.IsValid() ) Face( target.WorldPosition, 300 );
				WindUp();
				break;

			case State.Attack:
				Attack();
				break;

			case State.Recover:
			case State.Taunt:
			case State.Catch:
			case State.Stagger:
				if ( ActionDone ) Enter( State.Chase, null );
				break;

			case State.ThrowWindUp:
				if ( target.IsValid() ) Face( target.WorldPosition, 300 );
				if ( ActionClip == "eppla_atk_throw_s" && ActionDone ) Act( "eppla_atk_throw_loop" );
				if ( inState < PickChargeTime || ActionClip == "eppla_atk_throw_s" ) break;
				Enter( State.Throwing, "eppla_atk_throw" );
				Throw();
				break;

			case State.Throwing:
				if ( ActionClip == "eppla_atk_throw" && ActionDone ) Act( "eppla_atk_throw_follow" );
				if ( thrown.IsValid() ) break;
				Armed = true;
				Cue( "5142_pickax_catch" );
				Enter( State.Catch, "eppla_atk_throw_e" );
				break;

			case State.Guard:
				// The shield pawn holds its guard up while its target is close, and bashes once it's in reach.
				if ( !target.IsValid() || target.WorldPosition.Distance( WorldPosition ) > FarAttackRange * M * 0.5f ) { Enter( State.Chase, null ); break; }
				Face( target.WorldPosition, 200 );
				if ( inState > 1 && target.WorldPosition.Distance( WorldPosition ) <= AttackRange * M ) BeginAttack();
				break;
		}
	}

	void Chase()
	{
		target = Target( Senses?.SightRange ?? 1000 );
		if ( target is null )
		{
			Movement?.Stop();
			EnterIdle();
			return;
		}
		float distance = target.WorldPosition.Distance( WorldPosition );
		bool close = distance <= Reach * M, far = distance <= FarAttackRange * M;

		if ( Type == Kinds.Gun && far || Type == Kinds.Pickaxe && Armed && far && distance > AttackRange * M * 2 || close && Type != Kinds.Gun )
		{
			Movement?.Stop();
			if ( Type == Kinds.Shield && !close ) Enter( State.Guard, "eps_guard_loop" );
			else BeginAttack();
			return;
		}
		if ( Type == Kinds.Shield && distance <= FarAttackRange * M * 0.5f )
		{
			Movement?.Stop();
			Enter( State.Guard, "eps_guard_loop" );
			return;
		}
		Movement?.MoveTo( target.WorldPosition, Reach * M * 0.8f, WalkSpeed * M, target );
	}

	void BeginAttack()
	{
		float distance = target.WorldPosition.Distance( WorldPosition );
		switch ( Type )
		{
			case Kinds.Punch:
				Enter( State.WindUp, "epn_atk_charge_s" );
				Hold( "ef_en_epn_yh2_punch_omen", true ); // the game hangs it off the pawn, not the fist
				break;
			case Kinds.Lance:
				Enter( State.WindUp, "epl_atk_charge_s" );
				Hold( "ef_en_epn_yh2_lance_omen", true, bone: "Weapon_R" );
				break;
			case Kinds.Gun:
				Enter( State.WindUp, "epg_shot_s" );
				Hold( "ef_en_epn_yh2_shot_omen", true, Muzzle( "Weapon_R" ), "Weapon_R" );
				Cue( "5142_gun_charge" );
				break;
			case Kinds.Shield:
				hit = false;
				Enter( State.Attack, "eps_atk" );
				break;
			case Kinds.Pickaxe when distance > AttackRange * M:
				Enter( State.ThrowWindUp, "eppla_atk_throw_s" );
				Hold( "ef_en_epl_yh2_throw_omen", true, bone: "Weapon_R" );
				break;
			case Kinds.Pickaxe:
				Enter( State.WindUp, "eppla_atk_s" );
				Hold( "ef_en_epl_yh2_weaponR_omen", true, bone: "Weapon_R" );
				break;
		}
	}

	void WindUp()
	{
		if ( Type == Kinds.Gun && ActionClip == "epg_shot_s" && ActionDone ) Act( "epg_shot_pose_loop" );
		// The punch and lance pawns' Charge: the start, then the charge loop held until the charge time is up.
		if ( Type is Kinds.Punch or Kinds.Lance && ActionClip == $"{P}_atk_charge_s" && ActionDone ) Act( $"{P}_atk_charge" );
		if ( inState < ChargeTime || ActionClip is "epg_shot_s" || Type is Kinds.Punch or Kinds.Lance && ActionClip != $"{P}_atk_charge" || Type is Kinds.Pickaxe && !ActionDone ) return;
		hit = false;
		switch ( Type )
		{
			case Kinds.Punch:
			case Kinds.Lance:
				// Attack: the strike where it stands (no lunge in the game), the fist trailing or the lance's burst.
				Enter( State.Attack, $"{P}_atk_idle" );
				if ( Type == Kinds.Punch ) Hold( "ef_en_epn_yh2_punch_tail", true, bone: "Weapon_R" );
				else Effect( "ef_en_epn_yh2_lance_attack", attach: true, bone: "Weapon_R" );
				Cue( Type == Kinds.Punch ? "5142_punch" : "5142_spear" );
				break;
			case Kinds.Gun:
				Enter( State.Attack, "epg_shot" );
				Fire();
				break;
			case Kinds.Pickaxe:
				Enter( State.Attack, "eppla_atk_e" );
				Cue( "5142_pickax_swish" );
				Hold( "ef_en_epl_yh2_weaponR_tail", true, bone: "Weapon_R" );
				break;
		}
	}

	void Attack()
	{
		switch ( Type )
		{
			case Kinds.Punch:
			case Kinds.Lance:
				// It lands only if the fist or lance actually reaches the target; then it gloats (Joy), else waits.
				if ( !hit && target.IsValid() && Striking() ) { Land( "5142_punch" ); break; }
				if ( ActionDone ) Enter( State.Chase, null ); // the game's Wait, minus re-playing its seek
				break;

			case Kinds.Gun:
				if ( ActionDone ) Enter( State.Recover, "epg_shot_e" );
				break;

			case Kinds.Shield:
			case Kinds.Pickaxe:
				// The blow lands partway through the swing or bash, on whoever is in front within reach.
				if ( !hit && inState > 0.2f && target.IsValid() )
				{
					var to = target.WorldPosition - WorldPosition;
					if ( to.Length <= AttackRange * M * 1.3f && Vector3.Dot( to.WithZ( 0 ).Normal, WorldRotation.Forward ) > 0.4f )
					{
						Land( Type == Kinds.Pickaxe ? "5142_pickax_hit" : "5142_punch" );
						break;
					}
				}
				if ( ActionDone ) Enter( State.Chase, null );
				break;
		}
	}

	// Whether the weapon (the lance, or the fist) is touching the target right now.
	bool Striking()
	{
		var reach = target.GetBounds().Grow( 6 );
		if ( Type == Kinds.Lance && weapon.IsValid() ) return weapon.GetBounds().Overlaps( reach );
		return Renderer.TryGetBoneTransform( "Hand_R", out var fist ) && reach.Grow( 10 ).Contains( fist.Position );
	}

	// A blow that connected: hurt, its hit effect, and the gloat its type plays.
	void Land( string cue )
	{
		hit = true;
		Movement?.Stop();
		Hit( target, 20, "eggpawn" );
		Cue( cue );
		if ( Type == Kinds.Pickaxe ) Effect( "ef_en_epl_yh2_weaponR_hit", bone: "Weapon_R" );
		Enter( Type == Kinds.Shield ? State.Chase : State.Taunt, Type == Kinds.Shield ? null : $"{P}_atk_success" );
	}

	// The game fires from the gun model's Effect_shot node; the attached gun has no nodes here, so its muzzle is the
	// end of the gun pointing at the target. In the given bone's space, or the pawn's when bone is null.
	Vector3 Muzzle( string bone = null )
	{
		var aim = target.IsValid() ? (Center( target ) - Center( GameObject )).Normal : WorldRotation.Forward;
		var muzzle = weapon.IsValid() ? weapon.GetBounds().Center + aim * weapon.GetBounds().Size.Length * 0.45f : Center( GameObject );
		return bone is not null && Renderer.TryGetBoneTransform( bone, out var b ) ? b.PointToLocal( muzzle ) : WorldTransform.PointToLocal( muzzle );
	}

	void Fire()
	{
		var muzzle = WorldTransform.PointToWorld( Muzzle() );
		Effect( "ef_en_epn_yh2_muzzle", Muzzle() );
		Cue( "5142_gun_shot" );
		var aim = target.IsValid() ? (Center( target ) - muzzle).Normal : WorldRotation.Forward;
		var go = new GameObject( true, "egg pawn shot" ) { WorldPosition = muzzle, WorldRotation = Rotation.LookAt( aim ) };
		var shot = go.AddComponent<HedgehogBullet>();
		shot.Velocity = aim * 12 * M;
		shot.Damage = 10;
		shot.Shooter = GameObject;
		shot.Tracer = "EnemyEPawnSSH/ef_en_epn_yh2_bullet";
		shot.ModelPath = "mount://sonicgenerations/EnemyEPawnSSH/epm_en_epn_yh2_bullet.vmdl";
		go.NetworkSpawn();
	}

	void Throw()
	{
		var hand = Renderer.TryGetBoneTransform( "Weapon_R", out var bone ) ? bone.Position : Center( GameObject );
		var aim = target.IsValid() ? (Center( target ) - hand).WithZ( 0 ).Normal : WorldRotation.Forward;
		Armed = false;
		var go = new GameObject( true, "thrown pickaxe" ) { WorldPosition = hand, WorldRotation = Rotation.LookAt( aim ) };
		var pickaxe = go.AddComponent<ThrownPickaxe>();
		pickaxe.Thrower = this;
		pickaxe.Out = aim * PickDistance * M;
		pickaxe.Duration = PickThrowTime;
		go.NetworkSpawn();
		thrown = go;
	}

	// The shield pawn's guard turns away blows from the front: it reels back instead of taking them.
	protected override void OnDamaging( IDamageable.DamageEvent e )
	{
		if ( Type != Kinds.Shield || state is not (State.Guard or State.Chase or State.Walk or State.Wait) ) return;
		var from = (e.DamageInfo.Origin - WorldPosition).WithZ( 0 ).Normal;
		if ( Vector3.Dot( from, WorldRotation.Forward ) < 0.3f ) return;
		e.Cancelled = true;
		Movement?.Stop();
		Enter( State.Stagger, "eps_stagger_s" );
	}

	protected override void OnDamaged( IDamageable.DamageEvent e )
	{
		if ( Health <= 0 ) return;
		var from = e.DamageInfo.Origin - WorldPosition;
		Movement?.Stop();
		if ( state is State.Throwing ) return; // stays waiting for its pickaxe
		Enter( State.Seek, Vector3.Dot( from, WorldRotation.Forward ) >= 0 ? $"{P}_damage_f" : $"{P}_damage_b" );
	}

	protected override void OnDestroy()
	{
		if ( thrown.IsValid() ) thrown.Destroy();
		base.OnDestroy();
	}
}

/// <summary>
/// An Egg Pawn's thrown pickaxe: spins out to PickDistance and back to its thrower's hand over PickThrowTime, in
/// the game's whirlwind effect, hurting what it passes through.
/// </summary>
public sealed class ThrownPickaxe : Component
{
	[Property] public EggPawn Thrower { get; set; }
	[Property] public Vector3 Out { get; set; }
	[Property] public float Duration { get; set; } = 2;

	Vector3 start;
	TimeSince alive;
	readonly HashSet<GameObject> struck = new();
	SoundHandle[] hum = [];

	protected override void OnStart()
	{
		start = WorldPosition;
		alive = 0;
		var model = new GameObject( GameObject, true, "pickaxe" );
		model.AddComponent<ModelRenderer>().Model = Model.Load( "mount://sonicgenerations/EnemyEPawnPLA/enm_pawn_pla_Weapon_R_throw.vmdl" );
		Effects.Spawn( "EnemyEPawnPLA", "ef_en_epl_yh2_weapon_throw", GameObject, false );
		hum = Audio.Play( "EnemyEPawnCommon/52ENM_EPN.csb", "5142_pickax_fly", WorldPosition, 1, GameObject, looping: true );
	}

	protected override void OnDestroy()
	{
		foreach ( var h in hum ) h?.Stop( 0.1f );
	}

	protected override void OnUpdate()
	{
		// Out and back on a sine, drifting sideways a little so the return doesn't retrace the throw.
		float t = Math.Clamp( alive / Duration, 0, 1 );
		var home = Thrower.IsValid() && Thrower.Renderer.IsValid() && Thrower.Renderer.TryGetBoneTransform( "Weapon_R", out var hand ) ? hand.Position : start;
		var side = Vector3.Cross( Out.Normal, Vector3.Up ) * Out.Length * 0.15f;
		var along = Vector3.Lerp( start, home, t ) + Out * MathF.Sin( t * MathF.PI ) + side * MathF.Sin( t * MathF.PI * 2 );
		var previous = WorldPosition;
		WorldPosition = along;
		WorldRotation *= Rotation.FromPitch( 1080 * Time.Delta );

		if ( IsProxy ) return;
		foreach ( var hit in Scene.Trace.Ray( previous, along ).Radius( 12 ).IgnoreGameObjectHierarchy( GameObject ).IgnoreGameObjectHierarchy( Thrower?.GameObject ).RunAll() )
		{
			if ( hit.GameObject?.GetComponentInParent<Component.IDamageable>() is not Component victim || !struck.Add( victim.GameObject ) ) continue;
			if ( victim is BaseNpc npc && Thrower.IsValid() && npc.GetDisposition( Thrower.GameObject ) != Disposition.Hostile ) continue;
			var info = new DamageInfo( 15, Thrower?.GameObject, GameObject ) { Position = hit.HitPosition, Origin = previous };
			info.Tags.Add( "pickaxe" );
			((Component.IDamageable)victim).OnDamage( info );
			Audio.Play( "EnemyEPawnCommon/52ENM_EPN.csb", "5142_pickax_hit", hit.HitPosition );
		}
		if ( t >= 1 || !Thrower.IsValid() ) GameObject.Destroy();
	}
}
