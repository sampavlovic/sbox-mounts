namespace Source1;

internal static class BspWorldLightType
{
	public const int Surface = 0;
	public const int Point = 1;
	public const int Spotlight = 2;
	public const int SkyLight = 3;
	public const int QuakeLight = 4;
	public const int SkyAmbient = 5;
}

internal static class BspWorldLightFlags
{
	public const int InAmbientCube = 0x1;
}

internal static class BspContents
{
	public const int Solid = 0x1;
	public const int Window = 0x2;
	public const int Grate = 0x8;
	public const int Slime = 0x10;
	public const int Water = 0x20;
	public const int Opaque = 0x80;
	public const int PhysicsClip = 0x200;
	public const int Moveable = 0x4000;
	public const int PlayerClip = 0x10000;
	public const int NpcClip = 0x20000;
	public const int BulletClip = 0x400000;
	public const int Monster = 0x02000000;
	public const int Debris = 0x04000000;
	public const int Ladder = 0x20000000;
	public const int Hitbox = 0x40000000;
	public const int FluidMask = Slime | Water;
	public const int OpaqueMask = Solid | Opaque | Moveable;
}

internal static class BspSurfaceFlags
{
	public const int Sky2D = 0x2;
	public const int Sky = 0x4;
	public const int SkyMask = Sky2D | Sky;
	public const int Warp = 0x8;
	public const int NoShadows = 0x1000;
	public const int NoDraw = 0x80;
	public const int BumpLight = 0x800;
}
