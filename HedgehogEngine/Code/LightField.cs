using System;

namespace HedgehogEngine;

/// <summary>
/// A stage's light-field.lft: how Generations lights everything that isn't terrain. A k-d tree over the stage
/// splits cells in half along X, Y or Z (children at index and index + 1) down to leaves that interpolate
/// probes at their 8 corners. Each probe holds the light arriving from the 8 octants (sqrt encoded, like GI)
/// and the sun's visibility.
/// Root: { f32 aabb[6] (min, max per axis), u32 cellCount, cell[]* { u32 axis or 3 for a leaf, u32 index },
/// u32 probeCount, probe[]* { u8 rgb[8][3], u8 shadow }, u32 indexCount, u32 probeIndex[]* }.
/// Corners and octants are numbered x = 4, y = 2, z = 1.
/// </summary>
sealed class LightField
{
	const int Leaf = 3;
	const int ProbeSize = 25;
	const float VolumeSize = 128; // metres; a leaf is ~9 m, so this keeps a stage to a few hundred volumes

	readonly Mirage m;
	readonly int cells, probes, indices;

	LightField( Mirage m )
	{
		this.m = m;
		cells = m.Ptr( m.Root + 28 );
		probes = m.Ptr( m.Root + 36 );
		indices = m.Ptr( m.Root + 44 );
	}

	/// <summary>
	/// <see cref="LightProbeVolume"/>s covering the field, like Source 1's BSP leaves: ambient cubes from the octants,
	/// and the baked sun (<paramref name="sunIndex"/>) at the probes' sun visibility. Each subtree up to
	/// <see cref="VolumeSize"/> becomes one volume, sampled at its finest leaf spacing.
	/// </summary>
	public static int Build( Mirage m, GameObject parent, int sunIndex, string resourcePrefix )
	{
		var field = new LightField( m );
		var textures = new BspProbeTextures( resourcePrefix );
		int r = m.Root, volumes = 0;

		void Visit( int cell, Vector3 lo, Vector3 hi )
		{
			int axis = field.Axis( cell );
			var size = hi - lo;
			if ( axis != Leaf && MathF.Max( size.x, MathF.Max( size.y, size.z ) ) > VolumeSize )
			{
				var (lower, upper) = Halves( lo, hi, axis );
				Visit( field.Child( cell ), lo, lower.Hi );
				Visit( field.Child( cell ) + 1, upper.Lo, hi );
				return;
			}
			field.AddVolume( cell, lo, hi, parent, sunIndex, textures );
			volumes++;
		}

		Visit( 0, new Vector3( m.F32( r ), m.F32( r + 8 ), m.F32( r + 16 ) ), new Vector3( m.F32( r + 4 ), m.F32( r + 12 ), m.F32( r + 20 ) ) );
		textures.Finish();
		return volumes;
	}

	int Axis( int cell ) => m.I32( cells + cell * 8 );
	int Child( int cell ) => m.I32( cells + cell * 8 + 4 );

	static ((Vector3 Lo, Vector3 Hi) Lower, (Vector3 Lo, Vector3 Hi) Upper) Halves( Vector3 lo, Vector3 hi, int axis )
	{
		float mid = (lo[axis] + hi[axis]) * 0.5f;
		var lowerHi = hi; lowerHi[axis] = mid;
		var upperLo = lo; upperLo[axis] = mid;
		return ((lo, lowerHi), (upperLo, hi));
	}

	Vector3 FinestLeaf( int cell, Vector3 lo, Vector3 hi )
	{
		int axis = Axis( cell );
		if ( axis == Leaf ) return hi - lo;
		var (lower, upper) = Halves( lo, hi, axis );
		var a = FinestLeaf( Child( cell ), lower.Lo, lower.Hi );
		var b = FinestLeaf( Child( cell ) + 1, upper.Lo, upper.Hi );
		return new Vector3( MathF.Min( a.x, b.x ), MathF.Min( a.y, b.y ), MathF.Min( a.z, b.z ) );
	}

	/// <summary>The 8 octant colours and sun visibility at <paramref name="p"/>, trilinear between its leaf's corners.</summary>
	(Vector3[] Octants, float Shadow) Sample( int cell, Vector3 lo, Vector3 hi, Vector3 p )
	{
		int axis;
		while ( (axis = Axis( cell )) != Leaf )
		{
			var (lower, upper) = Halves( lo, hi, axis );
			if ( p[axis] < lower.Hi[axis] ) { cell = Child( cell ); hi = lower.Hi; }
			else { cell = Child( cell ) + 1; lo = upper.Lo; }
		}

		var f = (p - lo) / (hi - lo);
		var octants = new Vector3[8];
		float shadow = 0;
		for ( int c = 0; c < 8; c++ )
		{
			int probe = probes + m.I32( indices + (Child( cell ) + c) * 4 ) * ProbeSize;
			float w = ((c & 4) != 0 ? f.x : 1 - f.x) * ((c & 2) != 0 ? f.y : 1 - f.y) * ((c & 1) != 0 ? f.z : 1 - f.z);
			for ( int o = 0; o < 8; o++ )
			{
				int at = probe + o * 3;
				octants[o] += w * new Vector3( Decode( m.Data[at] ), Decode( m.Data[at + 1] ), Decode( m.Data[at + 2] ) );
			}
			shadow += w * m.Data[probe + 24] / 255f;
		}
		return (octants, shadow);
	}

	void AddVolume( int cell, Vector3 lo, Vector3 hi, GameObject parent, int sunIndex, BspProbeTextures textures )
	{
		var size = hi - lo;
		var finest = FinestLeaf( cell, lo, hi );
		int Count( int axis ) => Math.Clamp( (int)MathF.Ceiling( size[axis] / finest[axis] - 0.01f ), 2, 32 );

		// s&box x, y, z are Hedgehog z, x, y.
		var counts = new Vector3Int( Count( 2 ), Count( 0 ), Count( 1 ) );
		var data = new BspProbeTextureData( counts );
		Span<Vector3> cube = stackalloc Vector3[6];
		Span<int> lights = stackalloc int[4];
		Span<float> strengths = stackalloc float[4];
		lights.Fill( -1 );
		lights[0] = sunIndex;

		for ( int z = 0; z < counts.z; z++ )
			for ( int y = 0; y < counts.y; y++ )
				for ( int x = 0; x < counts.x; x++ )
				{
					// Probes sit at cell centres, where LightProbeVolume reads them.
					var p = lo + size * new Vector3( (y + 0.5f) / counts.y, (z + 0.5f) / counts.z, (x + 0.5f) / counts.x );
					var (octants, shadow) = Sample( cell, lo, hi, p );

					// Ambient cube faces in s&box's +X, -X, +Y, -Y, +Z, -Z: each averages the four octants facing it.
					cube[0] = Face( octants, 1, true ); cube[1] = Face( octants, 1, false );
					cube[2] = Face( octants, 4, true ); cube[3] = Face( octants, 4, false );
					cube[4] = Face( octants, 2, true ); cube[5] = Face( octants, 2, false );
					strengths.Clear();
					strengths[0] = sunIndex < 0 ? 0 : shadow;
					data.Write( x + counts.x * (y + counts.y * z), cube, lights, strengths );
				}

		var bounds = BBox.FromPoints( [ModelLoader.Convert( lo ) * ModelLoader.Scale, ModelLoader.Convert( hi ) * ModelLoader.Scale] );
		var go = new GameObject( false, "light field" ) { Parent = parent, LocalPosition = bounds.Center };
		var volume = go.AddComponent<LightProbeVolume>();
		volume.Bounds = new BBox( bounds.Mins - bounds.Center, bounds.Maxs - bounds.Center );
		textures.Add( volume, counts, data ); // packed into shared atlases with same-XY volumes when Build finishes
		go.Enabled = true;
	}

	static float Decode( byte value ) => value / 255f * (value / 255f);

	static Vector3 Face( Vector3[] octants, int bit, bool positive )
	{
		var sum = Vector3.Zero;
		for ( int o = 0; o < 8; o++ )
			if ( ((o & bit) != 0) == positive ) sum += octants[o];
		return sum / 4;
	}
}
