using System;
using Sandbox.Physics;

namespace Source1;

public sealed class MapClipRules : Component
{
	[Flags]
	internal enum Channels { None = 0, Player = 1, Npc = 2, Physics = 4, Bullet = 8 }

	internal const Channels AllChannels = Channels.Player | Channels.Npc | Channels.Physics | Channels.Bullet;
	internal const string PlayerClip = "source1_playerclip";
	internal const string NpcClip = "source1_npcclip";
	internal const string ActorClip = "source1_actorclip";
	internal const string Debris = "source1_debris";
	internal const string WeaponPickup = "source1_weapon";

	private const uint ActorSolid = BspContents.Solid | BspContents.Window | BspContents.Grate | BspContents.Moveable | BspContents.Monster;
	private const uint ShotSolid = BspContents.Solid | BspContents.Window | BspContents.Moveable | BspContents.BulletClip | BspContents.Monster | BspContents.Debris | BspContents.Hitbox;

	internal static Channels Classify( uint contents )
	{
		var channels = Channels.None;
		if ( (contents & (ActorSolid | BspContents.PlayerClip)) != 0 ) channels |= Channels.Player;
		if ( (contents & (ActorSolid | BspContents.NpcClip)) != 0 ) channels |= Channels.Npc;
		if ( (contents & (ActorSolid | BspContents.PhysicsClip)) != 0 ) channels |= Channels.Physics;
		if ( (contents & ShotSolid) != 0 ) channels |= Channels.Bullet;
		return channels;
	}

	internal static bool IsClip( Channels channels ) => channels != Channels.None && channels != AllChannels;

	internal static string ClipTag( Channels channels ) => channels switch
	{
		Channels.Player => PlayerClip,
		Channels.Npc => NpcClip,
		Channels.Player | Channels.Npc => ActorClip,
		_ => $"source1_clip_{(int)channels:x}",
	};

	protected override void OnEnabled() => Ensure( Scene );

	internal static void Ensure( Scene scene )
	{
		var world = scene.PhysicsWorld;
		if ( world?.CollisionRules is {} rules && rules is not Rules )
			world.CollisionRules = new Rules( rules );
	}

	private sealed class Rules : CollisionRules
	{
		public Rules( CollisionRules original )
		{
			Defaults = new( original.Defaults );
			Pairs = new( original.Pairs );

			for ( var mask = 1; mask < (int)AllChannels; mask++ )
			{
				var channels = (Channels)mask;
				var tag = ClipTag( channels );
				Defaults[tag] = ResultFor( channels, Channels.Physics );
				Pairs[(tag, "player")] = ResultFor( channels, Channels.Player );
				Pairs[(tag, "npc")] = ResultFor( channels, Channels.Npc );
				Pairs[(tag, "bullet")] = ResultFor( channels, Channels.Bullet );
			}

			// Source break debris can pass through other debris as the pieces separate.
			Pairs[(Debris, Debris)] = Result.Ignore;
			// A weapon can touch the player for pickup without pushing either physics body.
			Pairs[(WeaponPickup, "player")] = Result.Trigger;
			OnValidate();
		}

		private static Result ResultFor( Channels channels, Channels flag ) => (channels & flag) != 0 ? Result.Collide : Result.Ignore;
	}
}
