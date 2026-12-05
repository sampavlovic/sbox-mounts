using System;
using System.Buffers.Binary;
using System.IO;

namespace Source1;

/// <summary>
/// Rebuilds a patched pak's pages from the paks below it in its chain, as rtech_game.dll does while loading one. The
/// patch's edit stream is a list of commands, each a prefix-coded opcode and, for the first four, a prefix-coded size:
/// copy source bytes, skip them, insert new bytes, or replace them with new ones. The last three replace one byte (or
/// two) and then copy, with a fixed size. New bytes come from a data block whose offset leads the stream. The source is
/// the decompressed paks read in order, each without its header.
/// </summary>
internal sealed class RPakPatcher
{
	private enum Op { Copy, Skip, Insert, Replace, ReplaceOneThenCopy3, ReplaceOneThenCopy7, ReplaceTwoThenCopy }

	private static readonly long[] FixedSizes = [0, 0, 0, 0, 3, 7, 6];

	public readonly record struct SourceSegment( long Length, Func<ReadOnlyMemory<byte>> Load );

	private readonly byte[] _stream;
	private readonly SourceSegment[] _segments;
	private readonly long _sourceLength;
	private long _segmentStart;
	private int _segmentIndex;
	private ReadOnlyMemory<byte> _current;
	private long _sourcePosition;
	private int _dataPosition;

	private ulong _bits;
	private int _consumed;
	private int _cursor;
	private readonly byte[] _ops = new byte[64], _opLengths = new byte[64];
	private readonly byte[] _sizeExponents = new byte[256], _sizeLengths = new byte[256];

	private Op _op;
	private long _left;

	/// <param name="stream">The patch edit stream.</param>
	/// <param name="segments">The paks the patch reads from, in chain order, loaded on demand and released once passed.</param>
	/// <param name="sourceStart">Where the pages this pak carries itself start in the source chain.</param>
	/// <param name="ownSize">The size of those pages, which are copied before the first command.</param>
	public RPakPatcher( byte[] stream, SourceSegment[] segments, long sourceStart, long ownSize )
	{
		_stream = new byte[stream.Length + 16];
		stream.CopyTo( _stream, 0 );
		_segments = segments;
		foreach ( var segment in segments )
			_sourceLength += segment.Length;
		_sourcePosition = sourceStart;

		var position = ReadCodeTable( 0, 6, _ops, _opLengths );
		position += ReadCodeTable( position, 8, _sizeExponents, _sizeLengths );
		var start = BinaryPrimitives.ReadUInt64LittleEndian( _stream.AsSpan( position ) );
		_dataPosition = position + (int)(start & 0xFFFFFF);
		_bits = start >> 24;
		_consumed = 24;
		_cursor = position + 8;

		_op = Op.Copy;
		_left = ownSize;
	}

	/// <summary>
	/// Reads a prefix code that fills a table of <c>2^bits</c> entries. Each byte is one code: its low bits are the code
	/// length minus one, the rest its value. Codes are assigned in order, each the last plus one, widened to its length,
	/// and stored bit-reversed so the table can be indexed by the next bits of the stream.
	/// </summary>
	private int ReadCodeTable( int start, int bits, byte[] values, byte[] lengths )
	{
		var lengthBits = 32 - System.Numerics.BitOperations.LeadingZeroCount( (uint)(bits - 2) );
		var lengthMask = (1 << lengthBits) - 1;
		var size = 1 << bits;
		var unfilled = size;
		var code = 0;
		var length = (_stream[start] & lengthMask) + 1;
		for ( var i = 0; ; i++ )
		{
			var entry = _stream[start + i];
			for ( var slot = ReverseBits( code, length ); slot < size; slot += 1 << length )
			{
				values[slot] = (byte)(entry >> lengthBits);
				lengths[slot] = (byte)length;
				unfilled--;
			}
			if ( unfilled == 0 )
				return i + 1;
			var next = (_stream[start + i + 1] & lengthMask) + 1;
			code = (code + 1) << (next - length);
			length = next;
		}
	}

	private static int ReverseBits( int code, int length )
	{
		var reversed = 0;
		for ( var i = 0; i < length; i++ )
			reversed |= ((code >> i) & 1) << (length - 1 - i);
		return reversed;
	}

	private ulong Take( int count )
	{
		var value = _bits & ((1UL << count) - 1);
		_bits >>= count;
		_consumed += count;
		return value;
	}

	private void NextCommand()
	{
		if ( _consumed > 0 )
		{
			_bits |= BinaryPrimitives.ReadUInt64LittleEndian( _stream.AsSpan( _cursor ) ) << (64 - _consumed);
			_cursor += _consumed >> 3;
			_consumed &= 7;
		}

		var index = (int)(_bits & 63);
		_op = (Op)_ops[index];
		Take( _opLengths[index] );
		if ( _op > Op.ReplaceTwoThenCopy )
			throw new InvalidDataException( $"Unknown RPak patch command {(int)_op}." );
		if ( _op <= Op.Replace )
		{
			index = (int)(_bits & 0xFF);
			int exponent = _sizeExponents[index];
			Take( _sizeLengths[index] );
			_left = (1L << exponent) + (long)Take( exponent );
		}
		else
		{
			_left = FixedSizes[(int)_op];
		}
	}

	/// <summary>Fills a page; returns false if the commands or the source ran out first.</summary>
	public bool Fill( Span<byte> page )
	{
		while ( !page.IsEmpty )
		{
			if ( _left == 0 )
				NextCommand();
			var before = (page.Length, _sourcePosition, _left, _op);
			Run( ref page );
			if ( before == (page.Length, _sourcePosition, _left, _op) )
				return false;
		}
		return true;
	}

	private long SourceLeft => _sourceLength - _sourcePosition;

	private void Run( ref Span<byte> page )
	{
		switch ( _op )
		{
			case Op.Copy:
				CopySource( ref page );
				break;
			case Op.Skip:
			{
				var count = Math.Min( _left, SourceLeft );
				_sourcePosition += count;
				_left -= count;
				break;
			}
			case Op.Insert:
				_left -= CopyData( ref page, Math.Min( _left, SourceLeft ) );
				break;
			case Op.Replace:
			{
				var count = CopyData( ref page, Math.Min( _left, SourceLeft ) );
				_sourcePosition += count;
				_left -= count;
				break;
			}
			case Op.ReplaceOneThenCopy3:
			case Op.ReplaceOneThenCopy7:
				if ( SourceLeft == 0 )
					return;
				_sourcePosition += CopyData( ref page, 1 );
				_op = Op.Copy;
				CopySource( ref page );
				break;
			case Op.ReplaceTwoThenCopy:
			{
				var count = Math.Min( 2, SourceLeft );
				if ( count == 0 )
					return;
				var copied = CopyData( ref page, count );
				_sourcePosition += copied;
				// The size covers only the copy; one replaced byte left over is finished as a replace-one command.
				if ( copied == 2 )
				{
					_op = Op.Copy;
					CopySource( ref page );
				}
				else
				{
					_op = Op.ReplaceOneThenCopy3;
				}
				break;
			}
		}
	}

	private ReadOnlySpan<byte> EnsureSegment()
	{
		while ( _segmentIndex < _segments.Length && _sourcePosition >= _segmentStart + _segments[_segmentIndex].Length )
		{
			_segmentStart += _segments[_segmentIndex].Length;
			_segments[_segmentIndex] = default;
			_current = default;
			_segmentIndex++;
		}
		if ( _segmentIndex >= _segments.Length )
			return default;
		if ( _current.IsEmpty )
			_current = _segments[_segmentIndex].Load();
		return _current.Span[(int)(_sourcePosition - _segmentStart)..];
	}

	private void CopySource( ref Span<byte> page )
	{
		var count = (int)Math.Min( Math.Min( _left, SourceLeft ), page.Length );
		var remaining = count;
		while ( remaining > 0 )
		{
			var available = EnsureSegment();
			if ( available.IsEmpty )
				break;
			var take = Math.Min( remaining, available.Length );
			available[..take].CopyTo( page );
			page = page[take..];
			_sourcePosition += take;
			remaining -= take;
		}
		_left -= count - remaining;
	}

	/// <summary>Copies up to <paramref name="limit"/> new bytes into the page and returns how many fit.</summary>
	private int CopyData( ref Span<byte> page, long limit )
	{
		var count = (int)Math.Min( limit, page.Length );
		_stream.AsSpan( _dataPosition, count ).CopyTo( page );
		_dataPosition += count;
		page = page[count..];
		return count;
	}
}
