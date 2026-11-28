using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace HedgehogEngine;

/// <summary>
/// Single-file Microsoft cabinets, which is how Generations PC packs each terrain group inside Stage.pfd.
/// Only the LZX folder type it uses is supported.
/// </summary>
public static class Cab
{
	public static byte[] Extract( ReadOnlySpan<byte> cab )
	{
		if ( cab.Length < 0x24 || Encoding.ASCII.GetString( cab[..4] ) != "MSCF" )
			throw new InvalidDataException( "Not a cabinet." );

		ushort flags = BinaryPrimitives.ReadUInt16LittleEndian( cab[0x1E..] );
		int p = 0x24, dataReserve = 0;
		if ( (flags & 4) != 0 ) // reserve fields present
		{
			p += 4 + BinaryPrimitives.ReadUInt16LittleEndian( cab[p..] );
			dataReserve = cab[0x27];
		}

		// CFFOLDER: { u32 firstData, u16 dataCount, u16 compression }. Terrain cabinets hold one folder and one file.
		int data = BinaryPrimitives.ReadInt32LittleEndian( cab[p..] );
		int blocks = BinaryPrimitives.ReadUInt16LittleEndian( cab[(p + 4)..] );
		int compression = BinaryPrimitives.ReadUInt16LittleEndian( cab[(p + 6)..] );
		if ( (compression & 0xF) != 3 )
			throw new NotSupportedException( $"Cabinet compression {compression & 0xF} is not LZX." );

		// CFDATA: { u32 checksum, u16 compressed, u16 uncompressed, reserve, bytes }. LZX state runs across blocks.
		var input = new MemoryStream();
		int size = 0;
		for ( int i = 0; i < blocks; i++ )
		{
			int compressed = BinaryPrimitives.ReadUInt16LittleEndian( cab[(data + 4)..] );
			size += BinaryPrimitives.ReadUInt16LittleEndian( cab[(data + 6)..] );
			data += 8 + dataReserve;
			input.Write( cab.Slice( data, compressed ) );
			data += compressed;
		}
		return new Lzx( input.GetBuffer().AsSpan( 0, (int)input.Length ).ToArray(), (compression >> 8) & 0x1F ).Decompress( size );
	}
}

/// <summary>
/// LZX as used in cabinets: 32 KiB frames of verbatim, aligned-offset and stored blocks over a sliding window,
/// read from little-endian 16-bit words most significant bit first.
/// </summary>
sealed class Lzx( byte[] input, int windowBits )
{
	const int FrameSize = 32768;
	const int MainLiterals = 256;
	const int LengthSymbols = 249;

	static readonly int[] ExtraBits = new int[52];
	static readonly int[] PositionBase = new int[52];

	static Lzx()
	{
		for ( int i = 0, j = 0; i < 51; i += 2 )
		{
			ExtraBits[i] = ExtraBits[i + 1] = j;
			if ( i != 0 && j < 17 ) j++;
		}
		for ( int i = 0, j = 0; i < 51; i++ )
		{
			PositionBase[i] = j;
			j += 1 << ExtraBits[i];
		}
	}

	int inPos;
	uint bitBuffer;
	int bitsLeft;

	void Ensure( int n )
	{
		while ( bitsLeft < n )
		{
			int lo = inPos < input.Length ? input[inPos] : 0;
			int hi = inPos + 1 < input.Length ? input[inPos + 1] : 0;
			inPos += 2;
			bitBuffer |= (uint)(lo | hi << 8) << (16 - bitsLeft);
			bitsLeft += 16;
		}
	}

	uint Bits( int n )
	{
		if ( n == 0 ) return 0;
		Ensure( n );
		uint v = bitBuffer >> (32 - n);
		bitBuffer <<= n;
		bitsLeft -= n;
		return v;
	}

	/// <summary>Canonical Huffman decoder, one bit at a time.</summary>
	sealed class Tree
	{
		public readonly byte[] Lengths;
		readonly int[] counts = new int[17];
		readonly int[] symbols;

		public Tree( int size )
		{
			Lengths = new byte[size];
			symbols = new int[size];
		}

		public void Build()
		{
			Array.Clear( counts );
			foreach ( var l in Lengths ) counts[l]++;
			counts[0] = 0;
			var offsets = new int[17];
			for ( int l = 1; l < 16; l++ ) offsets[l + 1] = offsets[l] + counts[l];
			for ( int s = 0; s < Lengths.Length; s++ )
				if ( Lengths[s] != 0 ) symbols[offsets[Lengths[s]]++] = s;
		}

		public int Decode( Lzx lzx )
		{
			int code = 0, first = 0, index = 0;
			for ( int l = 1; l <= 16; l++ )
			{
				code |= (int)lzx.Bits( 1 );
				int count = counts[l];
				if ( code - first < count ) return symbols[index + code - first];
				index += count;
				first = (first + count) << 1;
				code <<= 1;
			}
			throw new InvalidDataException( "Bad LZX Huffman code." );
		}
	}

	// Code lengths are sent as deltas against the previous block's, through a 20-symbol pretree.
	void ReadLengths( byte[] lengths, int first, int last )
	{
		var pretree = new Tree( 20 );
		for ( int i = 0; i < 20; i++ ) pretree.Lengths[i] = (byte)Bits( 4 );
		pretree.Build();

		for ( int x = first; x < last; )
		{
			int z = pretree.Decode( this );
			if ( z == 17 )
				for ( int run = (int)Bits( 4 ) + 4; run > 0; run-- ) lengths[x++] = 0;
			else if ( z == 18 )
				for ( int run = (int)Bits( 5 ) + 20; run > 0; run-- ) lengths[x++] = 0;
			else if ( z == 19 )
			{
				int run = (int)Bits( 1 ) + 4;
				int value = (lengths[x] - pretree.Decode( this ) + 17) % 17;
				for ( ; run > 0; run-- ) lengths[x++] = (byte)value;
			}
			else
			{
				lengths[x] = (byte)((lengths[x] - z + 17) % 17);
				x++;
			}
		}
	}

	public byte[] Decompress( int size )
	{
		int slots = windowBits switch { 20 => 42, 21 => 50, _ => windowBits * 2 };
		var main = new Tree( MainLiterals + slots * 8 );
		var length = new Tree( LengthSymbols );
		var aligned = new Tree( 8 );
		var output = new byte[size];
		int pos = 0, r0 = 1, r1 = 1, r2 = 1;
		int blockType = 0, blockRemaining = 0, blockLength = 0;

		int e8FileSize = Bits( 1 ) != 0 ? (int)(Bits( 16 ) << 16 | Bits( 16 )) : 0;

		for ( int frameStart = 0; frameStart < size; frameStart += FrameSize )
		{
			int frameEnd = Math.Min( frameStart + FrameSize, size );
			while ( pos < frameEnd )
			{
				if ( blockRemaining == 0 )
				{
					if ( blockType == 3 )
					{
						if ( (blockLength & 1) != 0 ) inPos++; // stored blocks pad to 16 bits
						bitBuffer = 0;
						bitsLeft = 0;
					}

					blockType = (int)Bits( 3 );
					blockRemaining = blockLength = (int)(Bits( 16 ) << 8 | Bits( 8 ));
					switch ( blockType )
					{
						case 2:
							for ( int i = 0; i < 8; i++ ) aligned.Lengths[i] = (byte)Bits( 3 );
							aligned.Build();
							goto case 1;
						case 1:
							ReadLengths( main.Lengths, 0, MainLiterals );
							ReadLengths( main.Lengths, MainLiterals, main.Lengths.Length );
							main.Build();
							ReadLengths( length.Lengths, 0, LengthSymbols );
							length.Build();
							break;
						case 3:
							// Realign to the next word (a whole one if already aligned), then R0-R2 are stored raw.
							if ( bitsLeft == 0 ) Ensure( 16 );
							bitBuffer = 0;
							bitsLeft = 0;
							r0 = BinaryPrimitives.ReadInt32LittleEndian( input.AsSpan( inPos ) );
							r1 = BinaryPrimitives.ReadInt32LittleEndian( input.AsSpan( inPos + 4 ) );
							r2 = BinaryPrimitives.ReadInt32LittleEndian( input.AsSpan( inPos + 8 ) );
							inPos += 12;
							break;
						default:
							throw new InvalidDataException( $"Bad LZX block type {blockType}." );
					}
				}

				int limit = Math.Min( frameEnd, pos + blockRemaining );
				int start = pos;
				if ( blockType == 3 )
				{
					input.AsSpan( inPos, limit - pos ).CopyTo( output.AsSpan( pos ) );
					inPos += limit - pos;
					pos = limit;
				}
				else
				{
					while ( pos < limit )
					{
						int symbol = main.Decode( this );
						if ( symbol < MainLiterals )
						{
							output[pos++] = (byte)symbol;
							continue;
						}

						symbol -= MainLiterals;
						int matchLength = symbol & 7;
						if ( matchLength == 7 ) matchLength += length.Decode( this );
						matchLength += 2;

						int slot = symbol >> 3, offset;
						if ( slot == 0 ) offset = r0;
						else if ( slot == 1 ) { offset = r1; r1 = r0; r0 = offset; }
						else if ( slot == 2 ) { offset = r2; r2 = r0; r0 = offset; }
						else
						{
							int extra = ExtraBits[slot];
							offset = PositionBase[slot] - 2;
							if ( blockType == 2 && extra >= 3 )
								offset += (int)(Bits( extra - 3 ) << 3) + aligned.Decode( this );
							else
								offset += (int)Bits( extra );
							r2 = r1; r1 = r0; r0 = offset;
						}

						if ( offset > pos || pos + matchLength > frameEnd )
							throw new InvalidDataException( "LZX match is out of range." );
						for ( int i = 0; i < matchLength; i++, pos++ )
							output[pos] = output[pos - offset];
					}
				}
				blockRemaining -= pos - start;
			}

			// Frames end on a 16-bit boundary.
			if ( bitsLeft > 0 ) Ensure( 16 );
			int drop = bitsLeft & 15;
			bitBuffer <<= drop;
			bitsLeft -= drop;
		}

		// Matches read untranslated bytes, so x86 CALL targets are only made relative again once everything is decoded.
		for ( int frameStart = 0, frame = 0; e8FileSize != 0 && frameStart < size && frame < 32768; frameStart += FrameSize, frame++ )
		{
			int end = Math.Min( frameStart + FrameSize, size ) - 10;
			for ( int i = frameStart, at = frameStart; i < end; )
			{
				if ( output[i++] != 0xE8 ) { at++; continue; }
				int absolute = BinaryPrimitives.ReadInt32LittleEndian( output.AsSpan( i ) );
				if ( absolute >= -at && absolute < e8FileSize )
					BinaryPrimitives.WriteInt32LittleEndian( output.AsSpan( i ), absolute >= 0 ? absolute - at : absolute + e8FileSize );
				i += 4;
				at += 5;
			}
		}
		return output;
	}
}
