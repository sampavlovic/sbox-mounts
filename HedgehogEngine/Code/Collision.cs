using Sandbox.Mounting;
using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using Affine = System.Numerics.Matrix4x4;

namespace HedgehogEngine;

/// <summary>
/// A stage's collision (#stage.ar's stage_col.phy.hkx) as a collision-only model. Only the Havok 2010 classes
/// Generations' static collision uses are read: rigid bodies holding MOPP trees over storage extended meshes
/// (triangle subparts plus convex subparts), list shapes, boxes and convex hulls behind translate/transform wrappers.
/// </summary>
public class CollisionLoader( Archive archive, string file ) : ResourceLoader<GenerationsMount>
{
	protected override object Load()
	{
		var builder = Model.Builder.WithName( Path );
		Walk( archive.Read( file ), new Shapes(
			( vertices, indices ) => builder.AddCollisionMesh( vertices, indices ),
			points => builder.AddCollisionHull( points ),
			( a, b, radius ) => builder.AddCollisionCapsule( a, b, radius ),
			type => Log.Warning( $"{file}: skipping unsupported Havok shape {type}" ) ) );
		return builder.Create();
	}

	/// <summary>What a collision file holds, in s&amp;box space: triangle meshes, convex hulls and capsules.</summary>
	public record Shapes( Action<List<Vector3>, List<int>> Mesh, Action<List<Vector3>> Hull, Action<Vector3, Vector3, float> Capsule, Action<string> Unsupported = null );

	/// <summary>Every shape of every rigid body in a .phy.hkx.</summary>
	public static void Walk( byte[] data, Shapes to )
	{
		var havok = new Packfile( data );
		foreach ( var (body, type) in havok.Objects )
		{
			if ( type == "hkpRigidBody" )
				AddShape( havok, to, havok.Pointer( body + 16 ), havok.Transform( body + 240 ) );
		}
	}

	static void AddShape( Packfile h, Shapes to, int shape, Affine transform )
	{
		switch ( h.Type( shape ) )
		{
			case "hkpMoppBvTreeShape":
				AddShape( h, to, h.Pointer( shape + 52 ), transform );
				break;
			case "hkpStorageExtendedMeshShape":
				AddExtendedMesh( h, to, shape, transform );
				break;
			case "hkpListShape":
				for ( int i = 0; i < h.I32( shape + 28 ); i++ )
					AddShape( h, to, h.Pointer( h.Pointer( shape + 24 ) + i * 16 ), transform );
				break;
			case "hkpConvexTranslateShape":
				AddShape( h, to, h.Pointer( shape + 24 ), Affine.CreateTranslation( h.Vector( shape + 32 ) ) * transform );
				break;
			case "hkpConvexTransformShape":
				AddShape( h, to, h.Pointer( shape + 24 ), h.Transform( shape + 32 ) * transform );
				break;
			case "hkpConvexVerticesShape":
			{
				// Vertices come in blocks of four as { x[4], y[4], z[4] }.
				int blocks = h.Pointer( shape + 64 ), count = h.I32( shape + 76 );
				var points = new List<Vector3>( count );
				for ( int i = 0; i < count; i++ )
				{
					int block = blocks + i / 4 * 48 + i % 4 * 4;
					points.Add( Point( new System.Numerics.Vector3( h.F32( block ), h.F32( block + 16 ), h.F32( block + 32 ) ), transform ) );
				}
				to.Hull( points );
				break;
			}
			case "hkpBoxShape":
			{
				var half = h.Vector( shape + 32 );
				var corners = new List<Vector3>( 8 );
				for ( int i = 0; i < 8; i++ )
					corners.Add( Point( half * new System.Numerics.Vector3( (i & 1) != 0 ? 1 : -1, (i & 2) != 0 ? 1 : -1, (i & 4) != 0 ? 1 : -1 ), transform ) );
				to.Hull( corners );
				break;
			}
			case "hkpCapsuleShape": // { ..., f32 radius at +16, vertexA at +32, vertexB at +48 }
				to.Capsule( Point( h.Vector( shape + 32 ), transform ), Point( h.Vector( shape + 48 ), transform ), h.F32( shape + 16 ) * ModelLoader.Scale );
				break;
			case "hkpCylinderShape":
			{
				// { ..., f32 convexRadius +16, cylRadius +20, vertexA +32, vertexB +48, perpendicular1 +64, perpendicular2 +80 }
				// ponytail: 16-sided hull, raise the side count if round edges ever matter
				float radius = h.F32( shape + 16 ) + h.F32( shape + 20 );
				var a = h.Vector( shape + 32 ); var b = h.Vector( shape + 48 );
				var u = h.Vector( shape + 64 ) * radius; var v = h.Vector( shape + 80 ) * radius;
				var points = new List<Vector3>( 32 );
				for ( int i = 0; i < 16; i++ )
				{
					var offset = u * MathF.Cos( i * MathF.Tau / 16 ) + v * MathF.Sin( i * MathF.Tau / 16 );
					points.Add( Point( a + offset, transform ) );
					points.Add( Point( b + offset, transform ) );
				}
				to.Hull( points );
				break;
			}
			default:
				to.Unsupported?.Invoke( h.Type( shape ) );
				break;
		}
	}

	// Triangle subparts { ..., hkQsTransform at +64 } pair up with m_meshstorage; shape subparts are
	// { ..., hkArray<hkpConvexShape*> at +20, rotation at +32, translation at +48 }.
	static void AddExtendedMesh( Packfile h, Shapes to, int shape, Affine transform )
	{
		int subparts = h.Pointer( shape + 184 ), storage = h.Pointer( shape + 240 );
		for ( int i = 0; i < h.I32( shape + 188 ); i++ )
		{
			int subpart = subparts + i * 112;
			var placement = Affine.CreateScale( h.Vector( subpart + 96 ) ) * Affine.CreateFromQuaternion( h.Quaternion( subpart + 80 ) )
				* Affine.CreateTranslation( h.Vector( subpart + 64 ) ) * transform;

			// Mesh storage: hkVector4 vertices at +8 and 32-bit indices at +44, padded to four per triangle.
			int mesh = h.Pointer( storage + i * 4 );
			int vertexData = h.Pointer( mesh + 8 ), indexData = h.Pointer( mesh + 44 );
			var vertices = new List<Vector3>( h.I32( mesh + 12 ) );
			for ( int v = 0; v < h.I32( mesh + 12 ); v++ )
				vertices.Add( Point( h.Vector( vertexData + v * 16 ), placement ) );
			int indexCount = h.I32( mesh + 48 );
			var indices = new List<int>( indexCount / 4 * 3 );
			for ( int t = 0; t + 2 < indexCount; t += 4 )
				indices.AddRange( [h.I32( indexData + t * 4 ), h.I32( indexData + t * 4 + 4 ), h.I32( indexData + t * 4 + 8 )] );
			to.Mesh( vertices, indices );
		}

		int shapes = h.Pointer( shape + 196 );
		for ( int i = 0; i < h.I32( shape + 200 ); i++ )
		{
			int subpart = shapes + i * 64;
			var placement = Affine.CreateFromQuaternion( h.Quaternion( subpart + 32 ) ) * Affine.CreateTranslation( h.Vector( subpart + 48 ) ) * transform;
			for ( int c = 0; c < h.I32( subpart + 24 ); c++ )
				AddShape( h, to, h.Pointer( h.Pointer( subpart + 20 ) + c * 4 ), placement );
		}
	}

	static Vector3 Point( System.Numerics.Vector3 p, Affine transform ) =>
		ModelLoader.Convert( System.Numerics.Vector3.Transform( p, transform ) ) * ModelLoader.Scale;
}

/// <summary>
/// Vertical rays against a stage's collision before any physics exists (scene loaders build in a scene whose colliders
/// aren't live yet): triangles bucketed by a 2D grid, hulls and capsules by their footprint's top.
/// </summary>
sealed class GroundProbe
{
	const float Cell = 200; // inches
	readonly List<(Vector3 A, Vector3 B, Vector3 C)> triangles = new();
	readonly List<BBox> solids = new();
	readonly Dictionary<(int, int), List<int>> grid = new();

	public GroundProbe( IEnumerable<byte[]> collisionFiles )
	{
		foreach ( var data in collisionFiles )
			CollisionLoader.Walk( data, new CollisionLoader.Shapes(
				( vertices, indices ) =>
				{
					for ( int i = 0; i + 2 < indices.Count; i += 3 )
						Add( (vertices[indices[i]], vertices[indices[i + 1]], vertices[indices[i + 2]]) );
				},
				points => solids.Add( BBox.FromPoints( points ) ),
				( a, b, radius ) => solids.Add( BBox.FromPoints( [a, b] ).Grow( radius ) ) ) );
	}

	void Add( (Vector3 A, Vector3 B, Vector3 C) t )
	{
		int index = triangles.Count;
		triangles.Add( t );
		var box = BBox.FromPoints( [t.A, t.B, t.C] );
		for ( int x = (int)MathF.Floor( box.Mins.x / Cell ); x <= (int)MathF.Floor( box.Maxs.x / Cell ); x++ )
			for ( int y = (int)MathF.Floor( box.Mins.y / Cell ); y <= (int)MathF.Floor( box.Maxs.y / Cell ); y++ )
			{
				if ( !grid.TryGetValue( (x, y), out var cell ) ) grid[(x, y)] = cell = new();
				cell.Add( index );
			}
	}

	/// <summary>The highest surface at or below <paramref name="from"/> within <paramref name="depth"/> inches, if any.</summary>
	public Vector3? Down( Vector3 from, float depth )
	{
		float best = float.NegativeInfinity;
		if ( grid.TryGetValue( ((int)MathF.Floor( from.x / Cell ), (int)MathF.Floor( from.y / Cell )), out var cell ) )
			foreach ( int i in cell )
				if ( Height( triangles[i], from.x, from.y ) is { } z && z <= from.z && z > best ) best = z;
		foreach ( var box in solids )
			if ( from.x >= box.Mins.x && from.x <= box.Maxs.x && from.y >= box.Mins.y && from.y <= box.Maxs.y && box.Maxs.z <= from.z && box.Maxs.z > best )
				best = box.Maxs.z;
		return best >= from.z - depth ? from.WithZ( best ) : null;
	}

	// Where a vertical line through (x, y) crosses the triangle, if it does (barycentric in the xy plane).
	static float? Height( (Vector3 A, Vector3 B, Vector3 C) t, float x, float y )
	{
		float d = (t.B.y - t.C.y) * (t.A.x - t.C.x) + (t.C.x - t.B.x) * (t.A.y - t.C.y);
		if ( MathF.Abs( d ) < 1e-6f ) return null; // vertical: walls aren't ground
		float u = ((t.B.y - t.C.y) * (x - t.C.x) + (t.C.x - t.B.x) * (y - t.C.y)) / d;
		float v = ((t.C.y - t.A.y) * (x - t.C.x) + (t.A.x - t.C.x) * (y - t.C.y)) / d;
		if ( u < 0 || v < 0 || u + v > 1 ) return null;
		return u * t.A.z + v * t.B.z + (1 - u - v) * t.C.z;
	}
}

/// <summary>
/// A path file's grind rails as capsules. path.xml (SonicPath) holds geometries of Bezier splines, each knot an
/// invec / point / outvec in the node's space, and nodes placing them (translate, scale, rotate as x y z w); a grind's
/// spline is drawn as two parallel edges, the rail running midway. The capsules sit just under the line, which is where
/// the player's feet ride.
/// </summary>
public class RailLoader( Archive archive, string file ) : ResourceLoader<GenerationsMount>
{
	const float Radius = 0.12f; // metres: about a Generations rail's thickness

	protected override object Load()
	{
		var builder = Model.Builder.WithName( Path );
		var xml = System.Text.Encoding.UTF8.GetString( archive.Read( file ) );
		const System.Text.RegularExpressions.RegexOptions All = System.Text.RegularExpressions.RegexOptions.Singleline;
		static System.Numerics.Vector3 V( string text )
		{
			var p = text.Split( ' ', StringSplitOptions.RemoveEmptyEntries ).Select( t => float.Parse( t, System.Globalization.CultureInfo.InvariantCulture ) ).ToArray();
			return new( p[0], p[1], p.Length > 2 ? p[2] : 0 );
		}
		static string Tag( string body, string tag ) => System.Text.RegularExpressions.Regex.Match( body, $"<{tag}>([^<]*)</{tag}>" ) is { Success: true } m ? m.Groups[1].Value : null;

		var geometries = System.Text.RegularExpressions.Regex.Matches( xml, "<geometry id=\"([^\"]+)\"[^>]*>(.*?)</geometry>", All )
			.GroupBy( m => m.Groups[1].Value ).ToDictionary( g => g.Key, g => g.First().Groups[2].Value );
		foreach ( System.Text.RegularExpressions.Match node in System.Text.RegularExpressions.Regex.Matches( xml, "<node id=\"[^\"]*\" name=\"(grind[^\"]*)\">(.*?)</node>", All | System.Text.RegularExpressions.RegexOptions.IgnoreCase ) )
		{
			var body = node.Groups[2].Value;
			var url = System.Text.RegularExpressions.Regex.Match( body, "<instance url=\"#([^\"]+)\"" ).Groups[1].Value;
			if ( !geometries.TryGetValue( url, out var geometry ) ) continue;
			var rotate = (Tag( body, "rotate" ) ?? "0 0 0 1").Split( ' ', StringSplitOptions.RemoveEmptyEntries ).Select( t => float.Parse( t, System.Globalization.CultureInfo.InvariantCulture ) ).ToArray();
			var placement = System.Numerics.Matrix4x4.CreateScale( Tag( body, "scale" ) is { } sc ? V( sc ) : System.Numerics.Vector3.One )
				* System.Numerics.Matrix4x4.CreateFromQuaternion( new System.Numerics.Quaternion( rotate[0], rotate[1], rotate[2], rotate[3] ) )
				* System.Numerics.Matrix4x4.CreateTranslation( Tag( body, "translate" ) is { } tr ? V( tr ) : default );

			// The rail's knots: the average of the edges' (one edge, if that's all there is).
			var edges = System.Text.RegularExpressions.Regex.Matches( geometry, "<spline3d[^>]*>(.*?)</spline3d>", All )
				.Select( e => System.Text.RegularExpressions.Regex.Matches( e.Groups[1].Value, "<knot[^>]*>(.*?)</knot>", All )
					.Select( k => (In: V( Tag( k.Groups[1].Value, "invec" ) ), At: V( Tag( k.Groups[1].Value, "point" ) ), Out: V( Tag( k.Groups[1].Value, "outvec" ) )) ).ToArray() ).ToArray();
			if ( edges.Length == 0 || edges[0].Length < 2 ) continue;
			var knots = edges[0].Select( ( k, i ) => edges.Length > 1 && edges[1].Length == edges[0].Length
				? (In: (k.In + edges[1][i].In) / 2, At: (k.At + edges[1][i].At) / 2, Out: (k.Out + edges[1][i].Out) / 2) : k ).ToArray();

			Vector3 S( System.Numerics.Vector3 p ) => ModelLoader.Convert( System.Numerics.Vector3.Transform( p, placement ) ) * ModelLoader.Scale - Vector3.Up * Radius * ModelLoader.Scale;
			for ( int i = 0; i + 1 < knots.Length; i++ )
			{
				var (a, b, c, d) = (knots[i].At, knots[i].Out, knots[i + 1].In, knots[i + 1].At);
				int steps = Math.Clamp( (int)(System.Numerics.Vector3.Distance( a, d ) / 0.5f), 1, 400 ); // a capsule per half metre
				var previous = S( a );
				for ( int st = 1; st <= steps; st++ )
				{
					float t = st / (float)steps, u = 1 - t;
					var point = S( a * (u * u * u) + b * (3 * u * u * t) + c * (3 * u * t * t) + d * (t * t * t) );
					builder.AddCollisionCapsule( previous, point, Radius * ModelLoader.Scale );
					previous = point;
				}
			}
		}
		return builder.Create();
	}
}
