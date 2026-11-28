using Sandbox;
using System;

namespace HedgehogEngine;

/// <summary>
/// A Sonic Generations Glitter emitter: where its particles appear and which way they launch, in its local space
/// (s&amp;box axes, inches), on Glitter's timeline rather than the base emitter's Burst/Rate (leave those at 0).
/// The effect repeats every EffectLife frames; within it this emitter runs from EmitterStart for EmitterLife frames
/// (throughout when EmitterLoops), firing ParticlesPerEmission every EmissionInterval frames, or once when that's 0.
/// </summary>
[Title( "Glitter Emitter" )]
[Icon( "grain" )]
public sealed class GlitterEmitter : ParticleEmitter
{
	public enum ShapeType { Box, Cylinder, Sphere, Polygon }
	public enum DirectionMode { ParticleVelocity, Outward, Inward }

	/// <summary>Frames at 60 fps.</summary>
	[Property, Group( "Timeline" )] public float EffectLife { get; set; } = 60;
	[Property, Group( "Timeline" )] public float EmitterStart { get; set; }
	[Property, Group( "Timeline" )] public float EmitterLife { get; set; } = 60;
	[Property, Group( "Timeline" )] public bool EmitterLoops { get; set; }
	/// <summary>Run the effect's timeline once (a hit, an explosion) instead of repeating it like placed effects.</summary>
	[Property, Group( "Timeline" )] public bool OneShot { get; set; }
	[Property, Group( "Timeline" )] public float EmissionInterval { get; set; }
	[Property, Group( "Timeline" )] public float ParticlesPerEmission { get; set; } = 1;

	ParticleEffect effect;
	float time, countdown, carry;
	bool done;

	protected override void OnEnabled()
	{
		base.OnEnabled();
		effect = GetComponent<ParticleEffect>();
		if ( effect.IsValid() ) effect.OnPreStep += Step;
		time = 0;
		Restart();
	}

	protected override void OnDisabled()
	{
		if ( effect.IsValid() ) effect.OnPreStep -= Step;
		effect = null;
		base.OnDisabled();
	}

	void Restart()
	{
		countdown = 0; // so the first active frame emits
		carry = 0;
		done = false;
	}

	void Step( float delta )
	{
		float frames = delta * 60;
		time += frames;
		if ( EffectLife > 0 && time >= EffectLife )
		{
			if ( OneShot ) return;
			time %= EffectLife;
			Restart();
		}

		float t = time - EmitterStart;
		if ( t < 0 || done || !EmitterLoops && t >= EmitterLife ) return;

		countdown -= frames;
		while ( countdown <= 0 && !done )
		{
			// Fractions carry over, so 0.5 per emission fires every other one.
			for ( carry += ParticlesPerEmission; carry >= 1; carry-- )
				Emit( effect );
			if ( EmissionInterval > 0 ) countdown += EmissionInterval;
			else done = true;
		}
	}

	[Property] public ShapeType Shape { get; set; }

	/// <summary>Box extents.</summary>
	[Property] public Vector3 Size { get; set; }

	[Property] public float Radius { get; set; }

	/// <summary>Cylinder height along +Z.</summary>
	[Property] public float Height { get; set; }

	/// <summary>Cylinder arc in degrees.</summary>
	[Property] public float StartAngle { get; set; }
	[Property] public float EndAngle { get; set; } = 360;

	/// <summary>Sphere cap in degrees: polar angle from +Z, and the azimuth span around it.</summary>
	[Property] public float Latitude { get; set; } = 180;
	[Property] public float Longitude { get; set; } = 360;

	/// <summary>Polygon corners; each emission spawns one particle per corner.</summary>
	[Property] public int PointCount { get; set; } = 1;

	/// <summary>Spawn on the sphere's or cylinder's surface instead of anywhere inside it.</summary>
	[Property] public bool Surface { get; set; }

	/// <summary>Spheres and cylinders can launch away from or toward their centre instead of along Direction.</summary>
	[Property] public DirectionMode Emission { get; set; }

	/// <summary>Launch direction, randomised per axis by ±DirectionRandom before normalising.</summary>
	[Property] public Vector3 Direction { get; set; }
	[Property] public Vector3 DirectionRandom { get; set; }

	/// <summary>Launch speed ± SpeedRandom, in inches per second.</summary>
	[Property] public float Speed { get; set; }
	[Property] public float SpeedRandom { get; set; }

	/// <summary>Extra velocity in the emitter's space, inches per second: the particle's Tx/Ty/Tz curves (a slide over its life).</summary>
	[Property] public Vector3 Drift { get; set; }

	public override bool Emit( ParticleEffect target )
	{
		var random = Random.Shared;
		switch ( Shape )
		{
			case ShapeType.Polygon:
				int corners = Math.Max( PointCount, 1 );
				for ( int i = 0; i < corners; i++ )
				{
					float a = MathF.PI / 2 + i * MathF.Tau / corners;
					var corner = new Vector3( MathF.Sin( a ), MathF.Cos( a ), 0 );
					Launch( target, corner * Radius, corner );
				}
				return true;

			case ShapeType.Cylinder:
			{
				float a = random.Float( StartAngle, EndAngle ).DegreeToRadian();
				var outward = new Vector3( MathF.Sin( a ), MathF.Cos( a ), 0 );
				float r = Surface ? Radius : random.Float( 0, Radius );
				Launch( target, outward * r + Vector3.Up * random.Float( -Height, Height ) * 0.5f, outward );
				return true;
			}

			case ShapeType.Sphere:
			{
				float latitude = random.Float( 0, Latitude ).DegreeToRadian(), longitude = random.Float( -Longitude, Longitude ).DegreeToRadian() * 0.5f;
				var outward = new Vector3( MathF.Cos( longitude ) * MathF.Sin( latitude ), MathF.Sin( longitude ) * MathF.Sin( latitude ), MathF.Cos( latitude ) );
				Launch( target, outward * (Surface ? Radius : random.Float( 0, Radius )), outward );
				return true;
			}

			default:
				Launch( target, new Vector3( random.Float( -0.5f, 0.5f ), random.Float( -0.5f, 0.5f ), random.Float( -0.5f, 0.5f ) ) * Size, Vector3.Zero );
				return true;
		}
	}

	void Launch( ParticleEffect target, Vector3 position, Vector3 outward )
	{
		var random = Random.Shared;
		var direction = Emission switch
		{
			DirectionMode.Outward => outward,
			DirectionMode.Inward => -outward,
			_ => Direction,
		};
		direction += new Vector3( random.Float( -1, 1 ) * DirectionRandom.x, random.Float( -1, 1 ) * DirectionRandom.y, random.Float( -1, 1 ) * DirectionRandom.z );

		var p = target.Emit( WorldPosition + WorldRotation * position, Delta );
		if ( p is null ) return;
		if ( !direction.IsNearZeroLength )
			p.Velocity += WorldRotation * direction.Normal * (Speed + random.Float( -SpeedRandom, SpeedRandom ));
		p.Velocity += WorldRotation * Drift;
	}
}
