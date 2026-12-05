using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace Source1;

/// <summary>World-model rBSP v37 collision, grouped by the contents of each brush or triangle mesh.</summary>
internal static class RespawnWorldCollision
{
	private const int Planes = 0x01, TexData = 0x02, Vertices = 0x03, Models = 0x0e;
	private const int Triangles = 0x42, TricollNodes = 0x44, Tricolls = 0x45;
	private const int Grid = 0x55, Cells = 0x56, GeoSets = 0x57, Primitives = 0x59, Contents = 0x5b;
	private const int Brushes = 0x5c, PlaneOffsets = 0x5d, BrushSideProperties = 0x5e, TricollBevelIndices = 0x61;
	private const int ModelSize = 32, CellSize = 4, SetSize = 8, BrushSize = 32, TricollSize = 44, PlaneSize = 16, VertexSize = 12, TexDataSize = 36;
	// Bits 9-10 of CM_BRUSH_SIDE_PROPERTIES are unverified between 9-bit and 11-bit TexData widths; treat them as unresolved rather than truncating.
	private const int BrushSideTexDataMask = 0x1ff, BrushSideAmbiguousMask = 0x600;
	private enum Kind : uint { Brush = 0, Tricoll = 2, StaticProp = 3 }

	internal readonly record struct BrushHull( Vector3[] Vertices, int TexData );

	internal sealed class Group
	{
		internal List<BrushHull> BrushHulls { get; } = [];
		internal List<Vector3> TricollTriangles { get; } = [];
		internal List<int> TricollTexData { get; } = [];
	}

	internal static IReadOnlyDictionary<uint, Group> Read( Func<int, byte[]> lump )
	{
		var grid = lump( Grid );
		if ( grid.Length == 0 )
		{
			// A stripped map may still have shared model, vertex and plane tables. Only CM-specific lumps count.
			for ( var id = Cells; id <= TricollBevelIndices; id++ )
				if ( lump( id ).Length != 0 ) throw new InvalidDataException( $"Missing CM grid, found lump {id:X2}." );
			foreach ( var id in new[] { Triangles, TricollNodes, Tricolls } )
				if ( lump( id ).Length != 0 ) throw new InvalidDataException( $"Missing CM grid, found lump {id:X2}." );
			return null;
		}
		if ( grid.Length != 28 ) throw new InvalidDataException( "Invalid CM grid size." );

		var sets = Table( lump, GeoSets, SetSize );
		var end = WorldSetCount( grid, Table( lump, Cells, CellSize ), Table( lump, Models, ModelSize ), sets.Length / SetSize );
		var primitives = Table( lump, Primitives, 4 );
		var contents = Table( lump, Contents, 4 );
		var geometry = new Geometry( lump, I32( grid, 24 ) );
		var groups = new Dictionary<uint, Group>();
		var seen = new HashSet<(Kind, int, uint)>();

		void Add( uint packed )
		{
			var kind = (Kind)(packed >> 29);
			if ( kind == Kind.StaticProp ) return;

			var index = Index( packed );
			var mask = U32( Record( contents, packed & 0xff, 4, Contents ), 0 );
			if ( !seen.Add( (kind, index, mask) ) ) return;
			if ( !groups.TryGetValue( mask, out var output ) ) groups.Add( mask, output = new Group() );
			switch ( kind )
			{
				case Kind.Brush: output.BrushHulls.Add( geometry.ReadBrushHull( index ) ); break;
				case Kind.Tricoll: geometry.AddTricoll( index, output.TricollTriangles, output.TricollTexData ); break;
				default: throw new InvalidDataException( $"Unknown CM primitive type {(uint)kind} at index {index}." );
			}
		}

		for ( var i = 0; i < end; i++ )
		{
			var count = U16( sets, i * SetSize + 2 );
			if ( count == 0 ) continue;
			var packed = U32( sets, i * SetSize + 4 );
			if ( count == 1 ) { Add( packed ); continue; }

			var first = Index( packed );
			Range( first, count, primitives.Length / 4, Primitives );
			for ( var p = first; p < first + count; p++ ) Add( U32( primitives, p * 4 ) );
		}
		return groups;
	}

	// Model 0 owns the prefix before the first nonempty inline cell, including sets not referenced by the XY grid.
	private static int WorldSetCount( byte[] grid, byte[] cells, byte[] models, int setCount )
	{
		var width = I32( grid, 12 );
		var height = I32( grid, 16 );
		var xy = (long)width * height;
		var modelCount = models.Length / ModelSize;
		if ( width < 0 || height < 0 || modelCount == 0 || xy + modelCount != cells.Length / CellSize )
			throw new InvalidDataException( "CM cell count does not match grid and models." );
		if ( setCount == 0 ) throw new InvalidDataException( "Missing CM geosets." );

		var end = setCount;
		var cellCount = cells.Length / CellSize;
		for ( var i = (int)xy + 1; i < cellCount; i++ )
		{
			var start = U16( cells, i * CellSize );
			var count = U16( cells, i * CellSize + 2 );
			if ( count == 0 ) continue;
			Range( start, count, setCount, GeoSets );
			if ( end == setCount ) end = start;
			if ( start < end ) throw new InvalidDataException( "Inline CM cell overlaps world geosets." );
		}
		for ( var i = 0; i <= xy; i++ )
		{
			var count = U16( cells, i * CellSize + 2 );
			if ( count != 0 ) Range( U16( cells, i * CellSize ), count, end, GeoSets );
		}
		return end;
	}

	private sealed class Geometry( Func<int, byte[]> lump, int firstBrushPlane )
	{
		private readonly byte[] planes = Table( lump, Planes, PlaneSize ), offsets = Table( lump, PlaneOffsets, 2 ), brushes = Table( lump, Brushes, BrushSize );
		private readonly byte[] sideProperties = Table( lump, BrushSideProperties, 2 );
		private readonly byte[] vertices = Table( lump, Vertices, VertexSize ), triangles = Table( lump, Triangles, 4 ), tricolls = Table( lump, Tricolls, TricollSize );
		private readonly int texDataCount = Table( lump, TexData, TexDataSize ).Length / TexDataSize;

		private readonly List<Vector3> localVertices = [];
		private readonly HashSet<Vector3> hullVertices = [];

		internal void AddTricoll( int index, List<Vector3> output, List<int> outputTexData )
		{
			var header = Record( tricolls, index, TricollSize, Tricolls );
			var rawTexData = BinaryPrimitives.ReadInt16LittleEndian( header[4..] );
			if ( rawTexData < 0 || (texDataCount > 0 && rawTexData >= texDataCount) )
				throw new InvalidDataException( $"CM tricoll {index}: invalid texdata {rawTexData}." );
			var texData = texDataCount > 0 ? (int)rawTexData : -1;

			var vertexCount = BinaryPrimitives.ReadInt16LittleEndian( header[6..] );
			var count = U16( header, 8 );
			var firstVertex = I32( header, 12 );
			var firstTriangle = U32( header, 16 );
			if ( vertexCount <= 0 || count == 0 ) throw new InvalidDataException( $"Empty CM tricoll {index}." );
			Range( firstVertex, vertexCount, vertices.Length / VertexSize, Vertices );
			Range( firstTriangle, count, triangles.Length / 4, Triangles );
			localVertices.Clear();
			for ( var v = 0; v < vertexCount; v++ ) localVertices.Add( Vector( vertices, (firstVertex + v) * VertexSize ) );

			for ( var t = 0; t < count; t++ )
			{
				var word = U32( triangles, ((int)firstTriangle + t) * 4 );
				var a = (int)(word & 0x3ff);
				var b = a + (int)((word >> 10) & 0x7f);
				var c = a + (int)((word >> 17) & 0x7f);
				if ( b >= vertexCount || c >= vertexCount ) throw new InvalidDataException( $"CM tricoll {index}, triangle {t}: invalid local vertex." );
				var normal = Vector3.Cross( localVertices[b] - localVertices[a], localVertices[c] - localVertices[a] );
				var areaSquared = Dot( normal, normal );
				if ( !double.IsFinite( areaSquared ) || areaSquared == 0 ) throw new InvalidDataException( $"CM tricoll {index}, triangle {t}: degenerate face." );
				// Respawn's winding is reversed relative to the engine's front face.
				output.Add( localVertices[a] ); output.Add( localVertices[c] ); output.Add( localVertices[b] );
				outputTexData.Add( texData );
			}
		}

		internal BrushHull ReadBrushHull( int index )
		{
			var brush = Record( brushes, index, BrushSize, Brushes );
			var center = Vector( brush, 0 );
			var extent = Vector( brush, 16 );
			if ( extent.x <= 0 || extent.y <= 0 || extent.z <= 0 ) throw new InvalidDataException( $"CM brush {index}: invalid half-extents." );
			var sideCount = 6 + brush[13];
			var sides = new List<(Side Plane, int SideIndex)>( sideCount );
			for ( var axis = 0; axis < 3; axis++ )
			{
				var n = Vector3.Zero;
				n[axis] = 1;
				sides.Add( (new( n, extent[axis] ), axis * 2) );
				sides.Add( (new( -n, extent[axis] ), axis * 2 + 1) );
			}
			var first = I32( brush, 28 );
			if ( brush[13] != 0 ) Range( first, brush[13], offsets.Length / 2, PlaneOffsets );
			for ( var s = 0; s < brush[13]; s++ )
			{
				var lookup = first + s;
				var plane = Record( planes, (long)firstBrushPlane + lookup - U16( offsets, lookup * 2 ), PlaneSize, Planes );
				var n = Vector( plane, 0 );
				var d = BinaryPrimitives.ReadSingleLittleEndian( plane[12..] );
				if ( !float.IsFinite( d ) || Dot( n, n ) == 0 ) throw new InvalidDataException( $"CM brush {index}, side {s}: invalid plane." );
				var side = new Side( n, d - Dot( n, center ) );
				if ( !sides.Any( existing => existing.Plane == side ) ) sides.Add( (side, 6 + s) );
			}

			var face = new List<Vector3>();
			var scratch = new List<Vector3>();
			var faces = 0;
			var bestArea = 0d;
			var bestSide = -1;
			hullVertices.Clear();
			foreach ( var (side, sideIndex) in sides )
			{
				side.ProjectBox( extent, face );
				foreach ( var (clip, _) in sides )
				{
					if ( clip == side ) continue;
					clip.Clip( face, scratch );
					(face, scratch) = (scratch, face);
					if ( face.Count < 3 ) break;
				}
				var area = side.FaceArea( center, face );
				if ( area <= 0 ) continue;

				faces++;
				if ( area > bestArea )
				{
					bestArea = area;
					bestSide = sideIndex;
				}
				foreach ( var point in face ) hullVertices.Add( center + point );
			}
			if ( faces < 4 || hullVertices.Count < 4 ) throw new InvalidDataException( $"CM brush {index}: planes do not enclose a solid." );

			var texData = ResolveBrushTexData( index, first, sideCount, bestSide );
			return new BrushHull( hullVertices.ToArray(), texData );
		}

		private int ResolveBrushTexData( int brushIndex, int firstPlaneOffset, int sideCount, int bestSide )
		{
			if ( sideProperties.Length == 0 || texDataCount == 0 || bestSide < 0 ) return -1;
			var sideBase = (long)brushIndex * 6 + firstPlaneOffset;
			Range( sideBase, sideCount, sideProperties.Length / 2, BrushSideProperties );
			var raw = U16( sideProperties, (int)(sideBase + bestSide) * 2 );
			if ( (raw & BrushSideAmbiguousMask) != 0 ) return -1;
			var candidate = raw & BrushSideTexDataMask;
			return candidate < texDataCount ? candidate : -1;
		}
	}

	private readonly record struct Side( Vector3 Normal, double Distance )
	{
		// Project the brush's box onto this plane along its largest normal component. The other
		// half-spaces clip that rectangle into the face, including bevel planes that yield no area.
		internal void ProjectBox( Vector3 extent, List<Vector3> face )
		{
			face.Clear();
			var axis = Math.Abs( Normal.x ) >= Math.Abs( Normal.y ) ? 0 : 1;
			if ( Math.Abs( Normal.z ) > Math.Abs( Normal[axis] ) ) axis = 2;
			var u = (axis + 1) % 3;
			var v = (axis + 2) % 3;
			for ( var i = 0; i < 4; i++ )
			{
				var point = Vector3.Zero;
				point[u] = i is 1 or 2 ? extent[u] : -extent[u];
				point[v] = i >= 2 ? extent[v] : -extent[v];
				point[axis] = (float)((Distance - Dot( Normal, point )) / Normal[axis]);
				if ( !float.IsFinite( point[axis] ) ) throw new InvalidDataException( "CM brush plane projection exceeds coordinate range." );
				face.Add( point );
			}
			if ( Normal[axis] < 0 ) face.Reverse();
		}

		internal void Clip( List<Vector3> face, List<Vector3> result )
		{
			result.Clear();
			var previous = face[^1];
			var before = Dot( Normal, previous ) - Distance;
			foreach ( var current in face )
			{
				var after = Dot( Normal, current ) - Distance;
				if ( (before < 0 && after > 0) || (before > 0 && after < 0) )
					result.Add( previous + (current - previous) * (float)(before / (before - after)) );
				if ( after <= 0 ) result.Add( current );
				(previous, before) = (current, after);
			}
		}

		internal double FaceArea( Vector3 center, List<Vector3> face )
		{
			if ( face.Count < 3 ) return 0;
			var normalLength = Math.Sqrt( Dot( Normal, Normal ) );
			var a = center + face[0];
			var doubledArea = 0d;
			for ( var i = 1; i + 1 < face.Count; i++ )
			{
				var b = center + face[i];
				var c = center + face[i + 1];
				var area = Dot( Vector3.Cross( b - a, c - a ), Normal );
				if ( !double.IsFinite( area ) ) throw new InvalidDataException( "CM brush face exceeds coordinate range." );
				if ( area > 0 ) doubledArea += area;
			}
			return doubledArea > 0 ? doubledArea / (2d * normalLength) : 0;
		}
	}

	private static double Dot( Vector3 a, Vector3 b ) => (double)a.x * b.x + (double)a.y * b.y + (double)a.z * b.z;
	private static int Index( uint primitive ) => (int)((primitive >> 8) & 0x1fffff);
	private static int I32( ReadOnlySpan<byte> data, int offset ) => BinaryPrimitives.ReadInt32LittleEndian( data[offset..] );
	private static uint U32( ReadOnlySpan<byte> data, int offset ) => BinaryPrimitives.ReadUInt32LittleEndian( data[offset..] );
	private static ushort U16( ReadOnlySpan<byte> data, int offset ) => BinaryPrimitives.ReadUInt16LittleEndian( data[offset..] );

	private static byte[] Table( Func<int, byte[]> lump, int id, int stride )
	{
		var data = lump( id );
		if ( data.Length % stride != 0 ) throw new InvalidDataException( $"CM lump {id:X2} ends in a partial record ({stride} bytes per record)." );
		return data;
	}

	private static void Range( long first, int count, int total, int id )
	{
		if ( first < 0 || first + count > total ) throw new InvalidDataException( $"CM lump {id:X2}: range {first}+{count} exceeds {total} records." );
	}

	private static ReadOnlySpan<byte> Record( byte[] data, long index, int stride, int id )
	{
		Range( index, 1, data.Length / stride, id );
		return data.AsSpan( (int)index * stride, stride );
	}

	private static Vector3 Vector( ReadOnlySpan<byte> data, int offset )
	{
		var v = new Vector3( BinaryPrimitives.ReadSingleLittleEndian( data[offset..] ), BinaryPrimitives.ReadSingleLittleEndian( data[(offset + 4)..] ), BinaryPrimitives.ReadSingleLittleEndian( data[(offset + 8)..] ) );
		if ( !float.IsFinite( v.x ) || !float.IsFinite( v.y ) || !float.IsFinite( v.z ) ) throw new InvalidDataException( "Non-finite CM vector." );
		return v;
	}
}
