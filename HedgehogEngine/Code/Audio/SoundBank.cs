using System;
using System.Buffers.Binary;

namespace HedgehogEngine;

/// <summary>
/// CRI ADX: a big-endian header ({ u16 0x8000, u16 data offset - 4, u8 encoding, u8 frame size, u8 bits, u8 channels,
/// u32 rate, u32 samples, u16 high-pass cutoff, u8 version, u8 flags }), then frames per channel of a u16 scale and
/// 4-bit deltas, predicted from the last two samples with coefficients derived from the cutoff.
/// </summary>
static class Adx
{
	public static (short[] Samples, int Channels, int Rate) Decode( byte[] data )
	{
		if ( data.Length < 0x14 || data[0] != 0x80 || data[1] != 0 )
			throw new InvalidDataException( "Not an ADX stream." );
		int start = BinaryPrimitives.ReadUInt16BigEndian( data.AsSpan( 2 ) ) + 4;
		int frameSize = data[5], channels = data[7];
		int rate = (int)BinaryPrimitives.ReadUInt32BigEndian( data.AsSpan( 8 ) );
		int total = (int)BinaryPrimitives.ReadUInt32BigEndian( data.AsSpan( 12 ) );
		int cutoff = BinaryPrimitives.ReadUInt16BigEndian( data.AsSpan( 16 ) );
		if ( data[4] != 3 || data[6] != 4 ) throw new NotSupportedException( $"ADX encoding {data[4]}/{data[6]} bits isn't supported." );
		if ( data[0x13] is 8 or 9 ) throw new NotSupportedException( "Encrypted ADX isn't supported." );

		double a = Math.Sqrt( 2 ) - Math.Cos( 2 * Math.PI * cutoff / rate ), b = Math.Sqrt( 2 ) - 1;
		double c = (a - Math.Sqrt( (a + b) * (a - b) )) / b;
		int coef1 = (int)Math.Floor( c * 8192 ), coef2 = (int)Math.Floor( c * c * -4096 );

		int perFrame = (frameSize - 2) * 2;
		var samples = new short[total * channels];
		var history = new int[channels * 2];
		for ( int frame = 0, offset = start; frame * perFrame < total; frame++ )
		{
			for ( int ch = 0; ch < channels; ch++, offset += frameSize )
			{
				if ( offset + frameSize > data.Length ) return (samples, channels, rate);
				int scale = BinaryPrimitives.ReadUInt16BigEndian( data.AsSpan( offset ) ) + 1;
				ref int h1 = ref history[ch * 2];
				ref int h2 = ref history[ch * 2 + 1];
				for ( int i = 0; i < perFrame; i++ )
				{
					int index = frame * perFrame + i;
					if ( index >= total ) break;
					int nibble = data[offset + 2 + i / 2];
					nibble = (i & 1) == 0 ? nibble >> 4 : nibble & 15;
					if ( nibble >= 8 ) nibble -= 16;
					int sample = Math.Clamp( nibble * scale + ((coef1 * h1 + coef2 * h2) >> 12), short.MinValue, short.MaxValue );
					h2 = h1;
					h1 = sample;
					samples[index * channels + ch] = (short)sample;
				}
			}
		}
		return (samples, channels, rate);
	}
}

/// <summary>
/// A .csb sound bank: @UTF tables CUE (name -> synth), SYNTH (tracks linking down to waveforms, with volume) and
/// SOUND_ELEMENT (ADX data, split into an intro and a loop part). Cues become SoundFiles on first use.
/// </summary>
sealed class SoundBank
{
	readonly UtfTable cues, synths, elements;
	readonly string name;

	SoundBank( string name, byte[] file )
	{
		this.name = name;
		var root = new UtfTable( file );
		UtfTable Table( string table ) => root.Find( "name", table ) is >= 0 and var r && root.Blob( r, "utf" ) is { } b ? new UtfTable( b ) : null;
		cues = Table( "CUE" );
		synths = Table( "SYNTH" );
		elements = Table( "SOUND_ELEMENT" );
	}

	static readonly Dictionary<string, SoundBank> banks = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>The bank <paramref name="file"/> (e.g. 52ENM_MTR.csb) out of archive <paramref name="archive"/>, cached.</summary>
	public static SoundBank Get( GenerationsMount host, string archive, string file )
	{
		var key = $"{archive}/{file}";
		lock ( banks )
		{
			if ( banks.TryGetValue( key, out var bank ) ) return bank;
			var data = host?.FindArchive( archive )?.TryRead( file );
			return banks[key] = data is null ? null : new SoundBank( key, data );
		}
	}

	public static void Clear()
	{
		lock ( banks ) banks.Clear();
	}

	/// <summary>
	/// A cue's synth tree: a waveform, or a track whose children all play together (layers, cmplxtype 0), take turns
	/// one per play (sequential, 2: Shadow's jet shoes push left, then right) or one picked at random (3). Volumes are
	/// thousandths and multiply down the tree.
	/// </summary>
	public sealed record Node( SoundFile Sound, SoundFile Loop, float Volume, Node[] Children, int Mode )
	{
		int turn;

		/// <summary>
		/// The sounds one play of this node makes, with their volumes. <paramref name="looping"/> takes waveforms'
		/// looping versions (their loop part repeating after the intro) where they have one.
		/// </summary>
		public IEnumerable<(SoundFile Sound, float Volume)> Pick( float volume = 1, bool looping = false )
		{
			volume *= Volume;
			if ( Sound is not null ) return [(looping ? Loop ?? Sound : Sound, volume)];
			if ( Children.Length == 0 ) return [];
			return Mode switch
			{
				2 => Children[turn++ % Children.Length].Pick( volume, looping ),
				3 => Game.Random.FromArray( Children ).Pick( volume, looping ),
				_ => Children.SelectMany( c => c.Pick( volume, looping ) ),
			};
		}
	}

	readonly Dictionary<string, Node> built = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>The cue's synth tree, or null when the bank has no such cue.</summary>
	public Node Cue( string cue )
	{
		lock ( built )
		{
			if ( built.TryGetValue( cue, out var existing ) ) return existing;
			int row = cues?.Find( "name", cue ) ?? -1;
			return built[cue] = row < 0 ? null : Synth( cues.String( row, "synth" ), 0 );
		}
	}

	Node Synth( string synth, int depth )
	{
		int row = synths?.Find( "synname", synth ) ?? -1;
		if ( row < 0 || depth > 8 ) return null;
		// Underwater-only branches (the uw_switch AISAC's "on" side) are left out: nothing here is underwater.
		if ( synths.String( row, "issetname" )?.Contains( "uw_switch2" ) == true ) return null;
		float volume = synths.Long( row, "volume", 1000 ) / 1000f;
		var links = (synths.String( row, "lnkname" ) ?? "").Split( (char)10, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries );
		if ( synths.Long( row, "syntype" ) == 0 )
			return Element( links.FirstOrDefault() ) is ({ } sound, var loop) ? new Node( sound, loop, volume, [], 0 ) : null;
		var children = links.Select( l => Synth( l, depth + 1 ) ).Where( c => c is not null ).ToArray();
		return new Node( null, null, volume, children, (int)synths.Long( row, "cmplxtype" ) );
	}

	// The element once through, and (when it has a loop part) a version that repeats from the loop part on.
	(SoundFile Once, SoundFile Loop) Element( string element )
	{
		int row = element is null ? -1 : elements?.Find( "name", element ) ?? -1;
		if ( row < 0 || elements.Blob( row, "data" ) is not { } parts ) return default;
		var table = new UtfTable( parts );
		var pcm = new List<short>();
		int channels = 1, rate = 32000, loopStart = -1;
		for ( int part = 0; part < table.Rows; part++ )
		{
			if ( table.Blob( part, "data" ) is not { } adx ) continue;
			try
			{
				var decoded = Adx.Decode( adx );
				if ( table.Long( part, "lpflg" ) != 0 && loopStart < 0 ) loopStart = pcm.Count / decoded.Channels;
				(channels, rate) = (decoded.Channels, decoded.Rate);
				pcm.AddRange( decoded.Samples );
			}
			catch ( Exception e ) when ( e is InvalidDataException or NotSupportedException )
			{
				Log.Warning( $"{name}: {element}: {e.Message}" );
			}
		}
		if ( pcm.Count == 0 ) return default;
		var bytes = new byte[pcm.Count * 2];
		Buffer.BlockCopy( pcm.ToArray(), 0, bytes, 0, bytes.Length );
		SoundFile Make( string suffix, int loop )
		{
			var sound = SoundFile.FromPcm( $"hedgehog/{name}/{element}{suffix}.vsnd", bytes, new SoundFile.PcmOptions { Channels = channels, Rate = (uint)rate, LoopStart = loop } );
			_ = sound.LoadAsync(); // native sounds load in the background; start now so the first play isn't skipped
			return sound;
		}
		return (Make( "", -1 ), loopStart >= 0 ? Make( "_loop", loopStart ) : null);
	}
}
