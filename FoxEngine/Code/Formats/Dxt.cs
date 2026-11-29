using System;
using System.Buffers.Binary;
using Parallel = Sandbox.Utility.Parallel;

namespace FoxEngine.Formats;

/// <summary>
/// CPU DXT1/DXT5 decode, used where Fox textures have to be repacked (terrain atlases). Block rows decode in parallel.
/// </summary>
internal static class Dxt
{
	public static byte[] Decode( byte[] data, int width, int height, bool dxt5 )
	{
		var output = new byte[width * height * 4];
		int blockSize = dxt5 ? 16 : 8;
		int blocksWide = (width + 3) / 4;

		// Each block row writes its own 4 output rows
		Parallel.For( 0, (height + 3) / 4, by => DecodeRow( data, output, by, blocksWide, width, height, blockSize, dxt5 ) );
		return output;
	}

	static void DecodeRow( byte[] data, byte[] output, int by, int blocksWide, int width, int height, int blockSize, bool dxt5 )
	{
		Span<byte> palette = stackalloc byte[16];
		Span<byte> alpha = stackalloc byte[8];
		int p = by * blocksWide * blockSize;

		for ( int bx = 0; bx < blocksWide; bx++, p += blockSize )
		{
			var colour = data.AsSpan( dxt5 ? p + 8 : p );
			ushort c0 = BinaryPrimitives.ReadUInt16LittleEndian( colour ), c1 = BinaryPrimitives.ReadUInt16LittleEndian( colour[2..] );
			uint indices = BinaryPrimitives.ReadUInt32LittleEndian( colour[4..] );
			bool fourColour = c0 > c1 || dxt5;

			Unpack565( c0, palette[0..] );
			Unpack565( c1, palette[4..] );
			for ( int k = 0; k < 3; k++ )
			{
				palette[8 + k] = (byte)(fourColour ? (2 * palette[k] + palette[4 + k]) / 3 : (palette[k] + palette[4 + k]) / 2);
				palette[12 + k] = (byte)(fourColour ? (palette[k] + 2 * palette[4 + k]) / 3 : 0);
			}
			palette[11] = 255;
			palette[15] = (byte)(fourColour ? 255 : 0);

			ulong alphaIndices = 0;
			if ( dxt5 )
			{
				alpha[0] = data[p];
				alpha[1] = data[p + 1];
				for ( int k = 2; k < 8; k++ )
				{
					alpha[k] = alpha[0] > alpha[1]
						? (byte)(((8 - k) * alpha[0] + (k - 1) * alpha[1]) / 7)
						: k < 6 ? (byte)(((6 - k) * alpha[0] + (k - 1) * alpha[1]) / 5) : (byte)(k == 6 ? 0 : 255);
				}

				for ( int k = 0; k < 6; k++ )
					alphaIndices |= (ulong)data[p + 2 + k] << (8 * k);
			}

			for ( int py = 0; py < 4; py++ )
			for ( int px = 0; px < 4; px++ )
			{
				int x = bx * 4 + px, y = by * 4 + py;
				if ( x >= width || y >= height ) continue;

				int pixel = py * 4 + px, o = (y * width + x) * 4;
				palette.Slice( (int)(indices >> (2 * pixel) & 3) * 4, 4 ).CopyTo( output.AsSpan( o ) );
				if ( dxt5 ) output[o + 3] = alpha[(int)(alphaIndices >> (3 * pixel) & 7)];
			}
		}
	}

	static void Unpack565( ushort c, Span<byte> rgba )
	{
		rgba[0] = (byte)((c >> 11 & 31) * 255 / 31);
		rgba[1] = (byte)((c >> 5 & 63) * 255 / 63);
		rgba[2] = (byte)((c & 31) * 255 / 31);
		rgba[3] = 255;
	}
}
