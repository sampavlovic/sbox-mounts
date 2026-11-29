using System;
using System.Buffers.Binary;
using System.IO;

namespace FoxEngine.Formats;

/// <summary>
/// Terrain tile (.htre), a Fox data-node file (v3/v4). Records start with a StrCode32 name hash; a node's data lives at
/// node + u32 [node+12] with size u32 [node+16], a parameter's value is at [record+8].
/// Grids are stored as four row-major quadrants in order top-left, top-right, bottom-left, bottom-right.
/// </summary>
internal sealed class HtreFile
{
	/// <summary>Row-major heights in metres, <see cref="Size"/> x <see cref="Size"/>.</summary>
	public float[] Heights { get; private init; }

	/// <summary>Row-major material weights, 4 bytes per sample summing to 255. Channel i weights <see cref="MaterialIds"/>[quadrant * 4 + i].</summary>
	public byte[] Weights { get; private init; }

	/// <summary>Terrain material (atlas cell) indices, 4 per quadrant in quadrant order. Null when the tile has no splat data.</summary>
	public byte[] MaterialIds { get; private init; }

	public int Size { get; private init; }

	public static HtreFile Read( byte[] data )
	{
		int formatRecord = FindRecord( data, "heightFormat" );
		int format = formatRecord < 0 ? 1 : BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( formatRecord + 8 ) );
		var heightBytes = NodeData( data, "heightMap" );
		if ( heightBytes.IsEmpty || format != 1 )
			throw new InvalidDataException( $"Unsupported htre (heightMap {heightBytes.Length} bytes, format {format})" );

		int size = (int)MathF.Sqrt( heightBytes.Length / 4 );
		var heights = new float[size * size];
		var raw = Unswizzle( heightBytes, size, 4 );
		for ( int i = 0; i < heights.Length; i++ )
			heights[i] = BinaryPrimitives.ReadSingleLittleEndian( raw.AsSpan( i * 4 ) );

		var weights = NodeData( data, "comboTexture" );
		var ids = NodeData( data, "materialIds" );
		bool hasSplat = weights.Length == size * size * 4 && ids.Length == 16;

		return new HtreFile
		{
			Size = size,
			Heights = heights,
			Weights = hasSplat ? Unswizzle( weights, size, 4 ) : null,
			MaterialIds = hasSplat ? ids.ToArray() : null,
		};
	}

	/// <summary>Quadrant index (0 TL, 1 TR, 2 BL, 3 BR) of a sample in the unswizzled grid.</summary>
	public int QuadrantOf( int row, int column ) => (row >= Size / 2 ? 2 : 0) + (column >= Size / 2 ? 1 : 0);

	static byte[] Unswizzle( ReadOnlySpan<byte> src, int size, int stride )
	{
		int half = size / 2;
		var dst = new byte[size * size * stride];
		for ( int i = 0; i < size * size; i++ )
		{
			int quadrant = i / (half * half), r = i % (half * half) / half, c = i % half;
			src.Slice( i * stride, stride ).CopyTo( dst.AsSpan( (((quadrant / 2) * half + r) * size + (quadrant % 2) * half + c) * stride ) );
		}

		return dst;
	}

	static ReadOnlySpan<byte> NodeData( byte[] data, string name )
	{
		int node = FindRecord( data, name );
		if ( node < 0 )
			return default;

		int offset = node + BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( node + 12 ) );
		int length = BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( node + 16 ) );
		return offset >= 0 && length >= 0 && offset + length <= data.Length ? data.AsSpan( offset, length ) : default;
	}

	/// <summary>Offset of the first record named <paramref name="name"/>, or -1.</summary>
	static int FindRecord( byte[] data, string name )
	{
		var hash = (uint)FoxHashing.StrCode64( name );
		for ( int p = 32; p + 20 <= data.Length; p += 4 )
		{
			if ( BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( p ) ) == hash )
				return p;
		}

		return -1;
	}
}
