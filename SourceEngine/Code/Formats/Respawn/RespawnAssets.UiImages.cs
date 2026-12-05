using System;
using System.Buffers.Binary;

namespace Source1;

/// <summary>
/// Titanfall 2's UI images (the paths RUI and weapon scripts name, such as hud_icon's
/// "r2_ui/menus/loadout_icons/primary_weapon/primary_r102"), packed into atlases by the ui RPaks' uimg assets.
/// </summary>
internal sealed partial class RespawnAssets
{
	private static readonly uint Uimg = RPakFile.FourCC( "uimg" );

	/// <summary>
	/// One image: its atlas texture and that atlas's size, its rect in the atlas (UV min and size, inset half a texel), the
	/// part of its frame that rect fills (minus left, minus top, right, bottom, as fractions; atlases trim empty margins)
	/// and the frame's size in pixels.
	/// </summary>
	internal readonly record struct UiImage( ulong Atlas, int AtlasWidth, int AtlasHeight, Vector4 Uv, Vector4 Crop, int Width, int Height );

	/// <summary>
	/// uimg v10, an atlas: its size at 8, image count at 12, then pointers to each image's frame rect (8 floats; the first
	/// four used here) at 0x10, frame size (u16 pairs) at 0x18, {hash, u16, u16 name offset} at 0x28 and the names at 0x30,
	/// and the atlas texture's GUID at 0x38. The CPU page holds each image's atlas rect.
	/// </summary>
	private static void ReadUiImages( RPakFile pak, RPakFile.Asset asset, Dictionary<string, UiImage> images )
	{
		if ( asset.Version != 10 || !asset.Cpu.IsValid )
			return;
		var header = pak.Read( asset.Header, 0x40 );
		int width = BinaryPrimitives.ReadUInt16LittleEndian( header[8..] );
		int height = BinaryPrimitives.ReadUInt16LittleEndian( header[10..] );
		int count = BinaryPrimitives.ReadUInt16LittleEndian( header[12..] );
		var atlas = BinaryPrimitives.ReadUInt64LittleEndian( header[0x38..] );
		var names = pak.ReadPointer( asset.Header, 0x30 );
		if ( count == 0 || !names.IsValid )
			return;
		var frames = pak.Read( pak.ReadPointer( asset.Header, 0x10 ), count * 32 );
		var sizes = pak.Read( pak.ReadPointer( asset.Header, 0x18 ), count * 4 );
		var entries = pak.Read( pak.ReadPointer( asset.Header, 0x28 ), count * 8 );
		var rects = pak.Read( asset.Cpu, count * 16 );
		float F( ReadOnlySpan<byte> span, int offset ) => BinaryPrimitives.ReadSingleLittleEndian( span[offset..] );
		for ( var i = 0; i < count; i++ )
		{
			var name = pak.ReadString( names with { Offset = names.Offset + BinaryPrimitives.ReadUInt16LittleEndian( entries[(i * 8 + 6)..] ) } );
			if ( string.IsNullOrEmpty( name ) )
				continue;
			images.TryAdd( name, new UiImage( atlas, width, height,
				new Vector4( F( rects, i * 16 ), F( rects, i * 16 + 4 ), F( rects, i * 16 + 8 ), F( rects, i * 16 + 12 ) ),
				new Vector4( F( frames, i * 32 ), F( frames, i * 32 + 4 ), F( frames, i * 32 + 8 ), F( frames, i * 32 + 12 ) ),
				BinaryPrimitives.ReadUInt16LittleEndian( sizes[(i * 4)..] ), BinaryPrimitives.ReadUInt16LittleEndian( sizes[(i * 4 + 2)..] ) ) );
		}
	}

	/// <summary>
	/// A UI image in its whole frame, transparent where the atlas trimmed it, decoded on the CPU from its atlas's largest
	/// permanent mip (the ui atlases keep their only mip in the pak, BC7 or RGBA8). Only the ui paks are searched; null
	/// when they lack it or the atlas is in another format.
	/// </summary>
	public Texture LoadUiImage( string name, string resourcePath = null )
	{
		for ( var pak = 0; pak < _paks.Count; pak++ )
		{
			if ( !Path.GetFileName( _paks[pak] ).StartsWith( "ui", StringComparison.OrdinalIgnoreCase )
				|| Extract( pak ).UiImages?.TryGetValue( name, out var image ) != true )
				continue;
			if ( !_assets.TryGetValue( image.Atlas, out var entry ) || !Extract( entry.Pak ).Textures.TryGetValue( image.Atlas, out var texture )
				|| TextureLayout.Read( texture.Header ) is not { Format: ImageFormat.BC7 or ImageFormat.RGBA8888 } layout )
			{
				Log.Trace( $"Titanfall 2: UI image '{name}': its atlas {image.Atlas:X16} is missing or not BC7/RGBA8." );
				return null;
			}
			// Permanent mips are stored smallest first, each padded to 16 bytes.
			var mip = layout.Streamed + layout.Optional;
			var offset = 0;
			for ( var smaller = layout.Total - 1; smaller > mip; smaller-- )
				offset += (layout.SlicePitch( smaller ) + 15) & ~15;
			var atlasMips = GetTextureMips( entry.Pak, image.Atlas );
			if ( atlasMips is null || offset + layout.SlicePitch( mip ) > atlasMips.Length )
			{
				Log.Trace( $"Titanfall 2: UI image '{name}': its atlas {image.Atlas:X16} permanent mips are unavailable." );
				return null;
			}
			var data = atlasMips.AsSpan( offset, layout.SlicePitch( mip ) );
			int atlasWidth = Math.Max( 1, layout.Width >> mip ), atlasHeight = Math.Max( 1, layout.Height >> mip );
			// A smaller mip shrinks the frame with it.
			var scale = atlasWidth / (float)image.AtlasWidth;
			int frameWidth = Math.Max( 1, (int)MathF.Round( image.Width * scale ) ), frameHeight = Math.Max( 1, (int)MathF.Round( image.Height * scale ) );
			// The UVs sit on the first and last texels' centres.
			var x = Math.Clamp( (int)MathF.Round( image.Uv.x * atlasWidth - 0.5f ), 0, atlasWidth - 1 );
			var y = Math.Clamp( (int)MathF.Round( image.Uv.y * atlasHeight - 0.5f ), 0, atlasHeight - 1 );
			var w = Math.Clamp( (int)MathF.Round( image.Uv.z * atlasWidth + 1 ), 1, atlasWidth - x );
			var h = Math.Clamp( (int)MathF.Round( image.Uv.w * atlasHeight + 1 ), 1, atlasHeight - y );
			var pixels = layout.Format == ImageFormat.BC7 ? Bc7.DecodeRect( data, atlasWidth, x, y, w, h ) : Rgba8( data, atlasWidth, x, y, w, h );

			var left = (int)MathF.Round( -image.Crop.x * frameWidth );
			var top = (int)MathF.Round( -image.Crop.y * frameHeight );
			var rgba = new byte[frameWidth * frameHeight * 4];
			for ( var row = 0; row < h; row++ )
			{
				var ty = top + row;
				if ( ty < 0 || ty >= frameHeight ) continue;
				for ( var column = 0; column < w; column++ )
				{
					var tx = left + column;
					if ( tx < 0 || tx >= frameWidth ) continue;
					var p = pixels[row * w + column];
					var o = (ty * frameWidth + tx) * 4;
					(rgba[o], rgba[o + 1], rgba[o + 2], rgba[o + 3]) = (p.r, p.g, p.b, p.a);
				}
			}
			return Texture.Create( frameWidth, frameHeight ).WithName( resourcePath ).WithData( rgba ).WithMips().Finish();
		}
		Log.Trace( $"Titanfall 2: UI image '{name}' is not in the ui RPaks." );
		return null;
	}

	private static Color32[] Rgba8( ReadOnlySpan<byte> data, int width, int x, int y, int w, int h )
	{
		var result = new Color32[w * h];
		for ( var row = 0; row < h; row++ )
			for ( var column = 0; column < w; column++ )
			{
				var o = ((y + row) * width + x + column) * 4;
				result[row * w + column] = new Color32( data[o], data[o + 1], data[o + 2], data[o + 3] );
			}
		return result;
	}
}

/// <summary>A Titanfall 2 UI image as a texture, such as a weapon script's hud_icon.</summary>
internal sealed class RespawnUiImageLoader( string name ) : ResourceLoader<SourceGameMount>
{
	protected override object Load() => (Host as R2.Mount)?.Assets?.LoadUiImage( name, Path );
}
