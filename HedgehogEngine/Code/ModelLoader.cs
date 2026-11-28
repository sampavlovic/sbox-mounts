using Sandbox.Mounting;
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace HedgehogEngine;

/// <summary>
/// .model (skinned or static) and .terrain-model. Root: { u32 meshCount, mesh[]* }, then for models
/// { u32 morphCount, morph[]*, u32 boneCount, bone[]*, matrix[]*, aabb* }. A mesh holds four submesh slots:
/// opaque, transparent, punch-through and a named special layer ("water", "transparentz"...).
/// </summary>
public class ModelLoader( Archive archive, string file ) : ResourceLoader<GenerationsMount>
{
	public const float Scale = 39.37f; // metres to inches

	/// <summary>Hedgehog is Y-up with +Z forward; s&amp;box is Z-up with +X forward. A cyclic swap keeps handedness.</summary>
	public static Vector3 Convert( Vector3 v ) => new( v.z, v.x, v.y );

	protected override object Load()
	{
		var m = new Mirage( archive.Read( file ) );
		bool terrain = file.EndsWith( ".terrain-model", StringComparison.OrdinalIgnoreCase );
		var bones = terrain ? [] : ReadBones( m );
		var meshes = new MeshSet( Host, archive, Path, bones.Count > 0 )
		{
			Sky = file.Contains( "sky", StringComparison.OrdinalIgnoreCase ), // every *sky* model is a dome (bms_sky, cpz_sky0...)
			HiddenBones = [.. Subtree( bones, "MouthReference_L" ), .. Subtree( bones, "Mouth_Side_02" ), .. Subtree( bones, "Mouth_Center" ), .. Subtree( bones, "mesh_mouth_dead2" )],
		};
		meshes.Add( m );
		foreach ( var bone in bones )
			meshes.Builder.AddBone( bone.Name, bone.Position, bone.Rotation, bone.Parent );
		if ( bones.Count > 0 )
			SkeletalAnimation.Add( Host, archive, file, meshes.Builder, bones, Path );
		return meshes.Create();
	}

	/// <summary>
	/// Character heads carry a second, mirrored mouth that the game swaps in by camera side (MouthReference_L on modern
	/// characters, Mouth_Side_02 on Classic Sonic); only the main one is kept. Classic Sonic's death mouths go too:
	/// mesh_mouth_dead1 under Mouth_Center, and mesh_mouth_dead2, which hangs off Head. Returns <paramref name="root"/> and every bone below it.
	/// </summary>
	static HashSet<int> Subtree( List<Bone> bones, string root )
	{
		var set = new HashSet<int>();
		var names = new HashSet<string>( StringComparer.OrdinalIgnoreCase ) { root };
		// Parents precede children in Hedgehog skeletons, so one pass collects the subtree.
		for ( int i = 0; i < bones.Count; i++ )
		{
			if ( !names.Contains( bones[i].Name ) && (bones[i].Parent is null || !names.Contains( bones[i].Parent )) ) continue;
			names.Add( bones[i].Name );
			set.Add( i );
		}
		return set;
	}

	/// <summary>Collects the submeshes of one or more Hedgehog models into a single s&amp;box model.</summary>
	internal sealed class MeshSet( GenerationsMount host, Archive archive, string name, bool skinned )
	{
		public readonly ModelBuilder Builder = Model.Builder.WithName( name );
		readonly List<Vector3> tracePositions = new();
		readonly List<int> traceIndices = new();
		readonly Dictionary<(string, int, Texture), Material> materials = new();

		/// <summary>Sky domes are drawn around the camera wherever their model sits, so they must never be culled.</summary>
		public bool Sky { get; init; }

		/// <summary>Triangles skinned wholly to these bones (by each vertex's heaviest influence) are left out.</summary>
		public HashSet<int> HiddenBones { get; init; }

		/// <param name="transform">Optional placement in Hedgehog space, row-vector convention.</param>
		/// <param name="gi">Baked lighting for a terrain instance, read through its second UV set.</param>
		public void Add( Mirage m, System.Numerics.Matrix4x4? transform = null, GenerationsMount.GI gi = null )
		{
			foreach ( var (at, slot) in Submeshes( m ) )
				AddSubmesh( m, at, slot, transform, gi );
		}

		void AddSubmesh( Mirage m, int at, int slot, System.Numerics.Matrix4x4? transform, GenerationsMount.GI gi )
		{
			var materialName = m.Str( m.Ptr( at ) );
			if ( !materials.TryGetValue( (materialName, slot, gi?.Page), out var material ) )
				materials[(materialName, slot, gi?.Page)] = material = host.Variant( archive, materialName, slot, gi );

			var (vertices, indices) = ReadSubmesh( m, at, transform, gi?.Rect );
			if ( HiddenBones is { Count: > 0 } hidden )
			{
				bool Hidden( int v )
				{
					var w = vertices[v].BlendWeights;
					var ids = vertices[v].BlendIndices;
					int heaviest = w.r >= w.g && w.r >= w.b && w.r >= w.a ? ids.r : w.g >= w.b && w.g >= w.a ? ids.g : w.b >= w.a ? ids.b : ids.a;
					return hidden.Contains( heaviest );
				}
				var kept = new List<int>( indices.Count );
				for ( int t = 0; t < indices.Count; t += 3 )
					if ( !(Hidden( indices[t] ) && Hidden( indices[t + 1] ) && Hidden( indices[t + 2] )) )
						kept.AddRange( [indices[t], indices[t + 1], indices[t + 2]] );
				indices = kept;
			}
			if ( indices.Count == 0 ) return;

			var mesh = new Mesh( material ) { Bounds = Sky ? BBox.FromPositionAndSize( 0, 1e7f ) : BBox.FromPoints( vertices.Select( v => v.Position ) ) };
			if ( skinned )
				mesh.CreateVertexBuffer( vertices.Count, vertices );
			else
				mesh.CreateVertexBuffer( vertices.Count, vertices.Select( v => new StaticVertex( v ) ).ToList() );
			mesh.CreateIndexBuffer( indices.Count, indices );
			Builder.AddMesh( mesh );

			int first = tracePositions.Count;
			tracePositions.AddRange( vertices.Select( v => v.Position ) );
			traceIndices.AddRange( indices.Select( i => i + first ) );
		}

		public Model Create()
		{
			Builder.AddTraceMesh( tracePositions, traceIndices );
			return Builder.Create();
		}
	}

	/// <summary>Every submesh's offset and slot: 0 opaque, 1 transparent, 2 punch-through, 3 special layers.</summary>
	internal static IEnumerable<(int At, int Slot)> Submeshes( Mirage m )
	{
		if ( m.Version < 5 )
			throw new InvalidDataException( $"Model version {m.Version} predates Generations." );

		int meshTable = m.Ptr( m.Root + 4 );
		for ( int i = 0; i < m.I32( m.Root ); i++ )
		{
			int mesh = m.Ptr( meshTable + i * 4 );
			for ( int slot = 0; slot < 3; slot++ )
			{
				int table = m.Ptr( mesh + slot * 8 + 4 );
				for ( int j = 0; j < m.I32( mesh + slot * 8 ); j++ )
					yield return (m.Ptr( table + j * 4 ), slot);
			}

			// The special slot is { u32 layerCount, name*[]*, (u32*)[]*, (submesh*[]*)[]* }.
			int counts = m.Ptr( mesh + 32 ), tables = m.Ptr( mesh + 36 );
			for ( int j = 0; j < m.I32( mesh + 24 ); j++ )
			{
				int table = m.Ptr( tables + j * 4 );
				for ( int k = 0; k < m.I32( m.Ptr( counts + j * 4 ) ); k++ )
					yield return (m.Ptr( table + k * 4 ), 3);
			}
		}
	}

	internal record struct Bone( string Name, string Parent, Vector3 Position, Rotation Rotation );

	static List<Bone> ReadBones( Mirage m )
	{
		int count = m.I32( m.Root + 16 );
		int definitions = m.Ptr( m.Root + 20 ), matrices = m.Ptr( m.Root + 24 );
		var names = new string[count];
		var bones = new List<Bone>( count );
		for ( int i = 0; i < count; i++ )
		{
			int bone = m.Ptr( definitions + i * 4 );
			int parent = m.I32( bone );
			names[i] = m.Str( m.Ptr( bone + 4 ) );

			// Row-major inverse bind matrices with the translation in the last column; transposed into
			// System.Numerics' row-vector convention, inverting yields the bone's model-space basis.
			int at = matrices + i * 64;
			var inverse = new System.Numerics.Matrix4x4(
				m.F32( at ), m.F32( at + 16 ), m.F32( at + 32 ), m.F32( at + 48 ),
				m.F32( at + 4 ), m.F32( at + 20 ), m.F32( at + 36 ), m.F32( at + 52 ),
				m.F32( at + 8 ), m.F32( at + 24 ), m.F32( at + 40 ), m.F32( at + 56 ),
				m.F32( at + 12 ), m.F32( at + 28 ), m.F32( at + 44 ), m.F32( at + 60 ) );
			System.Numerics.Matrix4x4.Invert( inverse, out var world );

			// Hedgehog's Z axis becomes s&box forward and its Y axis becomes up.
			var up = Convert( new Vector3( world.M21, world.M22, world.M23 ) );
			var forward = Convert( new Vector3( world.M31, world.M32, world.M33 ) );
			bones.Add( new Bone( names[i], parent < 0 ? null : names[parent],
				Convert( new Vector3( world.M41, world.M42, world.M43 ) ) * Scale,
				Rotation.LookAt( forward.Normal, up.Normal ) ) );
		}
		return bones;
	}

	/// <summary>
	/// Submesh: { material name*, u32 indexCount, u16 strip[]*, u32 vertexCount, u32 vertexSize, vertices*,
	/// declaration*, u32 boneCount, bone palette* }. Indices are triangle strips split by 0xFFFF.
	/// </summary>
	internal static (List<SkinnedVertex>, List<int>) ReadSubmesh( Mirage m, int at, System.Numerics.Matrix4x4? transform = null, Vector4? giRect = null )
	{
		int indexCount = m.I32( at + 4 ), strip = m.Ptr( at + 8 );
		int vertexCount = m.I32( at + 12 ), stride = m.I32( at + 16 ), vertexData = m.Ptr( at + 20 );
		int declaration = m.Ptr( at + 24 );
		int paletteCount = m.I32( at + 28 ), palette = m.Ptr( at + 32 );

		var bonePalette = new int[paletteCount];
		for ( int i = 0; i < paletteCount; i++ )
			bonePalette[i] = m.Version >= 6 ? m.U16( palette + i * 2 ) : m.Data[palette + i];

		var elements = new List<(int Offset, uint Type, int Usage, int Index)>();
		for ( int e = declaration; ; e += 12 )
		{
			uint offset = (uint)m.I32( e );
			if ( offset > 1000 ) break; // 0xFF0000 terminates the D3DVERTEXELEMENT9 list
			elements.Add( ((int)offset, (uint)m.I32( e + 4 ), m.U16( e + 8 ), m.Data[e + 10]) );
		}

		// Normals take the inverse transpose, so non-uniformly scaled terrain instances still shade right.
		var normalTransform = System.Numerics.Matrix4x4.Identity;
		if ( transform is { } placement && System.Numerics.Matrix4x4.Invert( placement, out var inverse ) )
			normalTransform = System.Numerics.Matrix4x4.Transpose( inverse );

		var vertices = new List<SkinnedVertex>( vertexCount );
		for ( int v = 0; v < vertexCount; v++ )
		{
			int b = vertexData + v * stride;
			Vector3 position = default, normal = Vector3.Up, tangent = Vector3.Forward, binormal = Vector3.Left;
			Vector4 uv0 = default, uv1 = default, color = Vector4.One, weights = new( 1, 0, 0, 0 ), boneIds = default;
			foreach ( var (offset, type, usage, index) in elements )
			{
				var value = ReadElement( m, b + offset, type );
				switch ( usage )
				{
					case 0: position = value; break;
					case 1: weights = value; break;
					case 2: boneIds = value; break;
					case 3: normal = (Vector3)value; break;
					case 5 when index == 0: uv0 = value; break;
					case 5 when index == 1: uv1 = value; break;
					case 6: tangent = (Vector3)value; break;
					case 7: binormal = (Vector3)value; break;
					case 10: color = value; break;
				}
			}

			if ( transform is { } t )
			{
				position = System.Numerics.Vector3.Transform( position, t );
				normal = System.Numerics.Vector3.TransformNormal( normal, normalTransform );
				tangent = System.Numerics.Vector3.TransformNormal( tangent, t );
				binormal = System.Numerics.Vector3.TransformNormal( binormal, t );
			}

			if ( giRect is { } rect ) // the second UV set spans the instance's own lightmap; move it onto the atlas page
				uv1 = new Vector4( uv1.x * rect.x + rect.z, uv1.y * rect.y + rect.w, 0, 0 );

			normal = Convert( normal ).Normal;
			tangent = Convert( tangent ).Normal;
			float sign = Vector3.Dot( Vector3.Cross( normal, tangent ), Convert( binormal ) ) < 0 ? -1 : 1;

			// Unused influences are 0xFF; fold rounding error into the first weight like the game does.
			Span<byte> ids = stackalloc byte[4];
			Span<byte> w = stackalloc byte[4];
			int total = 0;
			for ( int k = 0; k < 4; k++ )
			{
				int local = (int)boneIds[k];
				bool used = local < bonePalette.Length && weights[k] > 0;
				ids[k] = used ? (byte)Math.Min( bonePalette[local], 255 ) : (byte)0;
				w[k] = used ? (byte)MathF.Round( weights[k] * 255 ) : (byte)0;
				total += w[k];
			}
			w[0] = (byte)Math.Clamp( w[0] + 255 - total, 0, 255 );

			vertices.Add( new SkinnedVertex
			{
				Position = Convert( position ) * Scale,
				Normal = normal,
				Tangent = new Vector4( tangent, sign ),
				TexCoord0 = new Vector2( uv0.x, uv0.y ),
				TexCoord1 = new Vector2( uv1.x, uv1.y ),
				Color = new Color( color.x, color.y, color.z, color.w ),
				BlendIndices = new Color32( ids[0], ids[1], ids[2], ids[3] ),
				BlendWeights = new Color32( w[0], w[1], w[2], w[3] ),
			} );
		}

		return (vertices, Triangulate( m, strip, indexCount ));
	}

	// Strips are wound clockwise in Hedgehog's right-handed space; s&box wants the opposite, so each triangle is flipped.
	static List<int> Triangulate( Mirage m, int strip, int count )
	{
		var indices = new List<int>( count * 3 );
		int run = 0;
		for ( int i = 0; i < count; i++ )
		{
			int c = m.U16( strip + i * 2 );
			if ( c == 0xFFFF ) { run = 0; continue; }
			if ( ++run < 3 ) continue;

			int a = m.U16( strip + (i - 2) * 2 ), b = m.U16( strip + (i - 1) * 2 );
			if ( a == b || b == c || a == c ) continue;
			if ( run % 2 == 1 ) indices.AddRange( [a, c, b] ); // even triangle (a, b, c), flipped
			else indices.AddRange( [b, c, a] );               // odd triangle (b, a, c), flipped
		}
		return indices;
	}

	/// <summary>Decodes the Xbox-style D3DDECLTYPE values Generations stores in its vertex declarations.</summary>
	static Vector4 ReadElement( Mirage m, int at, uint type ) => type switch
	{
		0x2C83A4 => new Vector4( m.F32( at ), 0, 0, 1 ),                                       // FLOAT1
		0x2C23A5 => new Vector4( m.F32( at ), m.F32( at + 4 ), 0, 1 ),                          // FLOAT2
		0x2A23B9 => new Vector4( m.Vec3( at ), 1 ),                                              // FLOAT3
		0x1A23A6 => m.Vec4( at ),                                                                // FLOAT4
		0x1A2286 or 0x1A2386 => new Vector4( m.Data[at], m.Data[at + 1], m.Data[at + 2], m.Data[at + 3] ), // UBYTE4
		0x1A2086 or 0x1A2186 => new Vector4( m.Data[at], m.Data[at + 1], m.Data[at + 2], m.Data[at + 3] ) / 255f, // UBYTE4N
		0x182886 => new Vector4( m.Data[at + 1], m.Data[at + 2], m.Data[at + 3], m.Data[at] ) / 255f, // D3DCOLOR (ARGB)
		0x1A225A => new Vector4( m.U16( at ), m.U16( at + 2 ), m.U16( at + 4 ), m.U16( at + 6 ) ),  // USHORT4
		0x2C235F => new Vector4( (float)BitConverter.UInt16BitsToHalf( m.U16( at ) ), (float)BitConverter.UInt16BitsToHalf( m.U16( at + 2 ) ), 0, 1 ), // FLOAT16_2
		_ => default,
	};
}

[StructLayout( LayoutKind.Sequential )]
public struct SkinnedVertex
{
	[VertexLayout.Position] public Vector3 Position;
	[VertexLayout.Normal] public Vector3 Normal;
	[VertexLayout.Tangent] public Vector4 Tangent;
	[VertexLayout.TexCoord] public Vector2 TexCoord0;
	[VertexLayout.TexCoord( 1 )] public Vector2 TexCoord1;
	[VertexLayout.Color] public Color Color;
	[VertexLayout.BlendIndices] public Color32 BlendIndices;
	[VertexLayout.BlendWeight] public Color32 BlendWeights;
}

[StructLayout( LayoutKind.Sequential )]
public struct StaticVertex( SkinnedVertex v )
{
	[VertexLayout.Position] public Vector3 Position = v.Position;
	[VertexLayout.Normal] public Vector3 Normal = v.Normal;
	[VertexLayout.Tangent] public Vector4 Tangent = v.Tangent;
	[VertexLayout.TexCoord] public Vector2 TexCoord0 = v.TexCoord0;
	[VertexLayout.TexCoord( 1 )] public Vector2 TexCoord1 = v.TexCoord1;
	[VertexLayout.Color] public Color Color = v.Color;
}
