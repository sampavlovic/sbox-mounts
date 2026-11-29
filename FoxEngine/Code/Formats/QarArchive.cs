using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace FoxEngine.Formats;

internal sealed class QarArchive
{
	public string Path { get; }
	public uint Flags { get; private set; }
	public uint Version { get; private set; }
	public IReadOnlyList<QarEntry> Entries => _entries;

	readonly List<QarEntry> _entries = new();

	readonly Func<Stream> open;

	public static bool IsQar( Stream stream )
	{
		Span<byte> magic = stackalloc byte[4];
		return stream.Read( magic ) == 4 && BinaryPrimitives.ReadUInt32LittleEndian( magic ) == 0x52415153; // "SQAR"
	}

	/// <param name="path">Name for messages.</param>
	/// <param name="open">Opens a new seekable read stream over the archive; each entry read gets its own.</param>
	public QarArchive( string path, Func<Stream> open )
	{
		Path = path;
		this.open = open;
		using var stream = open();
		Read( stream );
	}

	void Read( Stream input )
	{
		const uint xorMask1 = 0x41441043;
		const uint xorMask2 = 0x11C22050;
		const uint xorMask3 = 0xD05608C3;
		const uint xorMask4 = 0x532C7319;

		Span<byte> buffer = stackalloc byte[4];
		
		input.ReadExactly( buffer );
		uint magicNumber = BinaryPrimitives.ReadUInt32LittleEndian( buffer );
		if ( magicNumber != 0x52415153 ) // "SQAR" in little-endian
			throw new InvalidDataException( "Invalid QAR archive magic number" );

		input.ReadExactly( buffer );
		Flags = BinaryPrimitives.ReadUInt32LittleEndian( buffer ) ^ xorMask1;
		
		input.ReadExactly( buffer );
		uint fileCount = BinaryPrimitives.ReadUInt32LittleEndian( buffer ) ^ xorMask2;
		
		input.ReadExactly( buffer );
		uint unknownCount = BinaryPrimitives.ReadUInt32LittleEndian( buffer ) ^ xorMask3;
		
		input.ReadExactly( buffer );
		_ = BinaryPrimitives.ReadUInt32LittleEndian( buffer ) ^ xorMask4;
		
		input.ReadExactly( buffer );
		_ = BinaryPrimitives.ReadUInt32LittleEndian( buffer ) ^ xorMask1;
		
		input.ReadExactly( buffer );
		Version = BinaryPrimitives.ReadUInt32LittleEndian( buffer ) ^ xorMask1;
		
		input.ReadExactly( buffer );
		_ = BinaryPrimitives.ReadUInt32LittleEndian( buffer ) ^ xorMask2;

		int blockShiftBits = (Flags & 0x800) > 0 ? 12 : 10;

		byte[] sectionsData = new byte[8 * fileCount];
		input.ReadExactly( sectionsData, 0, sectionsData.Length );
		ulong[] sections = DecryptSectionList( fileCount, sectionsData, Version );
		
		byte[] unknownData = new byte[16 * unknownCount];
		input.ReadExactly( unknownData, 0, unknownData.Length );

		foreach ( var section in sections )
		{
			ulong sectionBlock = section >> 40;
			ulong sectionOffset = sectionBlock << blockShiftBits;
			input.Position = (long)sectionOffset;

			var entry = new QarEntry();
			entry.Read( input, Version );
			_entries.Add( entry );
		}
	}

	static ulong[] DecryptSectionList( uint fileCount, byte[] sections, uint version )
	{
		uint[] xorTable =
		{
			0x41441043,
			0x11C22050,
			0xD05608C3,
			0x532C7319
		};

		ulong[] result = new ulong[fileCount];

		if ( version != 2 )
		{
			for ( int i = 0; i < result.Length; i++ )
			{
				int offset1 = i * sizeof( ulong );
				int offset2 = i * sizeof( ulong ) + sizeof( uint );
				uint i1 = BinaryPrimitives.ReadUInt32LittleEndian( sections.AsSpan( offset1 ) );
				uint i2 = BinaryPrimitives.ReadUInt32LittleEndian( sections.AsSpan( offset2 ) );
				int index1 = (i + (offset1 / 5)) % 4;
				int index2 = (i + (offset2 / 5)) % 4;
				i1 ^= xorTable[index1];
				i2 ^= xorTable[index2];

				result[i] = ((ulong)i2 << 32) | i1;
			}
		}
		else
		{
			uint xor = 0xA2C18EC3;
			for ( int i = 0; i < result.Length; i++ )
			{
				int offset1 = i * sizeof( ulong );
				int offset2 = i * sizeof( ulong ) + sizeof( uint );
				uint section1 = BinaryPrimitives.ReadUInt32LittleEndian( sections.AsSpan( offset1 ) );
				uint section2 = BinaryPrimitives.ReadUInt32LittleEndian( sections.AsSpan( offset2 ) );
				uint index1 = (uint)((xor + (offset1 / 5)) % 4);
				uint index2 = (uint)((xor + (offset2 / 5)) % 4);
				uint i1 = section1 ^ xorTable[index1];
				uint i2 = section2 ^ xorTable[index2];
				result[i] = ((ulong)i2 << 32) | i1;

				int rotation = (int)(i2 / 256) % 19;
				uint rotated = (i1 >> rotation) | (i1 << (32 - rotation));
				xor ^= rotated;
			}
		}

		return result;
	}

	public Stream OpenEntryStream( QarEntry entry )
	{
		ArgumentNullException.ThrowIfNull( entry );
		
		var fileStream = open();
		try
		{
			return entry.OpenStream( fileStream );
		}
		catch
		{
			fileStream.Dispose();
			throw;
		}
	}
}

internal sealed class QarEntry
{
	public ulong Hash { get; private set; }
	public uint Key { get; private set; }
	public uint Encryption { get; private set; }
	public string FilePath { get; private set; }
	public uint UncompressedSize { get; private set; }
	public uint CompressedSize { get; private set; }
	public long DataOffset { get; private set; }
	public byte[] DataHash { get; private set; }
	public uint Version { get; private set; }
	public bool IsCompressed => UncompressedSize != CompressedSize;

	public void Read( Stream stream, uint version )
	{
		const uint xorMask1 = 0x41441043;
		const uint xorMask2 = 0x11C22050;
		const uint xorMask3 = 0xD05608C3;
		const uint xorMask4 = 0x532C7319;

		Span<byte> buffer = stackalloc byte[4];
		
		stream.ReadExactly( buffer );
		uint hashLow = BinaryPrimitives.ReadUInt32LittleEndian( buffer ) ^ xorMask1;
		
		stream.ReadExactly( buffer );
		uint hashHigh = BinaryPrimitives.ReadUInt32LittleEndian( buffer ) ^ xorMask1;
		Hash = ((ulong)hashHigh << 32) | hashLow;
		
		stream.ReadExactly( buffer );
		uint size1 = BinaryPrimitives.ReadUInt32LittleEndian( buffer ) ^ xorMask2;
		
		stream.ReadExactly( buffer );
		uint size2 = BinaryPrimitives.ReadUInt32LittleEndian( buffer ) ^ xorMask3;
		
		Version = version;
		UncompressedSize = Version != 2 ? size1 : size2;
		CompressedSize = Version != 2 ? size2 : size1;

		stream.ReadExactly( buffer );
		uint md51 = BinaryPrimitives.ReadUInt32LittleEndian( buffer ) ^ xorMask4;
		
		stream.ReadExactly( buffer );
		uint md52 = BinaryPrimitives.ReadUInt32LittleEndian( buffer ) ^ xorMask1;
		
		stream.ReadExactly( buffer );
		uint md53 = BinaryPrimitives.ReadUInt32LittleEndian( buffer ) ^ xorMask1;
		
		stream.ReadExactly( buffer );
		uint md54 = BinaryPrimitives.ReadUInt32LittleEndian( buffer ) ^ xorMask2;
		
		byte[] md5Hash = new byte[16];
		BinaryPrimitives.WriteUInt32LittleEndian( md5Hash.AsSpan( 0 ), md51 );
		BinaryPrimitives.WriteUInt32LittleEndian( md5Hash.AsSpan( 4 ), md52 );
		BinaryPrimitives.WriteUInt32LittleEndian( md5Hash.AsSpan( 8 ), md53 );
		BinaryPrimitives.WriteUInt32LittleEndian( md5Hash.AsSpan( 12 ), md54 );
		DataHash = md5Hash;

		FilePath = FoxHashing.GetFileName( Hash );
		DataOffset = stream.Position;

		byte[] header = new byte[8];
		using ( Stream headerStream = new Decrypt1Stream( stream, (int)Version, header.Length, DataHash, hashLow: (uint)(Hash & 0xFFFFFFFF), leaveOpen: true ) )
		{
			headerStream.ReadExactly( header, 0, header.Length );
			Encryption = BinaryPrimitives.ReadUInt32LittleEndian( header );
		}

		if ( Encryption == Cryptography.Magic1 || Encryption == Cryptography.Magic2 )
		{
			Key = BinaryPrimitives.ReadUInt32LittleEndian( header.AsSpan( 4 ) );
		}
		else
		{
			Encryption = 0;
		}
	}

	public Stream OpenStream( Stream input )
	{
		input.Position = DataOffset;
		int dataSize = (int)CompressedSize;
		Stream stream = new Decrypt1Stream( input, (int)Version, dataSize, DataHash, hashLow: (uint)(Hash & 0xFFFFFFFF), leaveOpen: false );

		if ( Encryption == Cryptography.Magic1 || Encryption == Cryptography.Magic2 )
		{
			int headerSize = Cryptography.GetHeaderSize( Encryption );
			Span<byte> header = stackalloc byte[headerSize];
			stream.ReadExactly( header );
			dataSize -= headerSize;
			stream = new Decrypt2Stream( stream, dataSize, Key );
		}

		return IsCompressed ? Zlib.Inflate( stream ) : stream;
	}
}

internal static class Cryptography
{
	public const uint Magic1 = 0xA0F8EFE6;
	public const uint Magic2 = 0xE3F8EFE6;

	public static int GetHeaderSize( uint encryption ) => encryption switch
	{
		Magic1 => 8,
		Magic2 => 16,
		_ => 0
	};
}

internal sealed class Decrypt1Stream : Stream
{
	readonly Stream _input;
	readonly int _size;
	readonly int _version;
	readonly uint _hashLow;
	readonly bool _leaveOpen;
	readonly ulong _seed;
	int _position;

	public Decrypt1Stream( Stream input, int version, int size, byte[] dataHash, uint hashLow, bool leaveOpen )
	{
		_input = input;
		_version = version;
		_size = size;
		_hashLow = hashLow;
		_leaveOpen = leaveOpen;
		_seed = BinaryPrimitives.ReadUInt64LittleEndian( dataHash.AsSpan( (int)(hashLow % 2) * 8 ) );
	}

	protected override void Dispose( bool disposing )
	{
		if ( disposing && !_leaveOpen ) _input.Dispose();
		base.Dispose( disposing );
	}

	public override void Flush() => throw new NotSupportedException();
	public override long Seek( long offset, SeekOrigin origin ) => throw new NotSupportedException();
	public override void SetLength( long value ) => throw new NotSupportedException();

	public override int Read( byte[] buffer, int offset, int count )
	{
		if ( count > _size - _position )
		{
			count = _size - _position;
		}

		int bytesRead = _input.Read( buffer, offset, count );
		if ( bytesRead != 0 )
		{
			Decrypt1( buffer.AsSpan( offset, bytesRead ) );
		}

		_position += bytesRead;
		return bytesRead;
	}

	public override void Write( byte[] buffer, int offset, int count ) => throw new NotSupportedException();
	public override bool CanRead => true;
	public override bool CanSeek => false;
	public override bool CanWrite => false;
	public override long Length => _size;
	public override long Position { get => _position; set => throw new NotSupportedException(); }

	static readonly uint[] DecryptionTable = [0xBB8ADEDB, 0x65229958, 0x08453206, 0x88121302, 0x4C344955, 0x2C02F10C, 0x4887F823, 0xF3818583];

	/// <summary>
	/// XORs every 8 byte block with a key picked by the block's offset in the entry. Keyed on absolute position, so
	/// reads of any size and alignment decrypt the same.
	/// </summary>
	void Decrypt1( Span<byte> data )
	{
		for ( int i = 0; i < data.Length; )
		{
			long p = _position + i, block = p & ~7L;
			int index = 2 * (int)(_version != 2 ? (_hashLow + block / 11) % 4 : (long)((_hashLow + _seed + (ulong)(block / 11)) % 4));
			ulong key = DecryptionTable[index] | (ulong)DecryptionTable[index + 1] << 32;
			if ( _version == 2 ) key ^= _seed;

			if ( (p & 7) == 0 && i + 8 <= data.Length )
			{
				BinaryPrimitives.WriteUInt64LittleEndian( data[i..], BinaryPrimitives.ReadUInt64LittleEndian( data[i..] ) ^ key );
				i += 8;
			}
			else
			{
				data[i++] ^= (byte)(key >> (int)(8 * (p & 7)));
			}
		}
	}
}

internal sealed class Decrypt2Stream : Stream
{
	readonly Stream _input;
	readonly int _size;
	readonly uint _key;
	int _position;
	uint _blockKey;

	public Decrypt2Stream( Stream input, int size, uint key )
	{
		_input = input;
		_size = size;
		_key = 278 * key;
		_blockKey = key | ((key ^ 25974) << 16);
	}

	protected override void Dispose( bool disposing )
	{
		if ( disposing ) _input.Dispose();
		base.Dispose( disposing );
	}

	public override void Flush() => throw new NotSupportedException();
	public override long Seek( long offset, SeekOrigin origin ) => throw new NotSupportedException();
	public override void SetLength( long value ) => throw new NotSupportedException();

	public override int Read( byte[] buffer, int offset, int count )
	{
		if ( count > _size - _position )
		{
			count = _size - _position;
		}

		int bytesRead = _input.Read( buffer, offset, count );
		if ( bytesRead != 0 )
		{
			Decrypt2( buffer.AsSpan( offset, bytesRead ) );
		}

		_position += bytesRead;
		return bytesRead;
	}

	public override void Write( byte[] buffer, int offset, int count ) => throw new NotSupportedException();
	public override bool CanRead => true;
	public override bool CanSeek => false;
	public override bool CanWrite => false;
	public override long Length => _size;
	public override long Position { get => _position; set => throw new NotSupportedException(); }

	/// <summary>
	/// XORs every 4 byte word with the next value of a linear congruential key stream. A read that ends mid-word
	/// leaves the key on that word for the next read.
	/// </summary>
	void Decrypt2( Span<byte> data )
	{
		for ( int i = 0, p = _position; i < data.Length; )
		{
			if ( (p & 3) == 0 && i + 4 <= data.Length )
			{
				BinaryPrimitives.WriteUInt32LittleEndian( data[i..], BinaryPrimitives.ReadUInt32LittleEndian( data[i..] ) ^ _blockKey );
				i += 4; p += 4;
			}
			else
			{
				data[i++] ^= (byte)(_blockKey >> (8 * (p & 3)));
				if ( (p++ & 3) != 3 ) continue;
			}

			_blockKey = _key + 48828125 * _blockKey;
		}
	}
}

internal static class Zlib
{
	/// <summary>
	/// Inflates a zlib stream: DeflateStream past the 2 byte header, the Adler-32 trailer is left unread.
	/// </summary>
	public static Stream Inflate( Stream zlib )
	{
		Span<byte> header = stackalloc byte[2];
		zlib.ReadExactly( header );
		return new DeflateStream( zlib, CompressionMode.Decompress );
	}
}
