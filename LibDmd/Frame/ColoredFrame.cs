using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows.Media;
#if !LIBDMD_CORE
using System.Windows.Media.Imaging;
#endif
using LibDmd.Common;
using LibDmd.Frame;
using LibDmd.Output;
// ReSharper disable NonReadonlyMemberInGetHashCode

namespace LibDmd
{
	public class ColoredFrame : DmdFrame, ICloneable, IEqualityComparer<ColoredFrame>
	{
		/// <summary>
		/// Color palette
		/// </summary>
		public Color[] Palette { get; private set; }
		private RetainedBuffer<byte> _snapshotData;
		private RetainedBuffer<Color> _snapshotPalette;

		public static bool operator == (ColoredFrame x, ColoredFrame y) => Equals(x, y);
		public static bool operator != (ColoredFrame x, ColoredFrame y) => !Equals(x, y);

		#region Constructors

		public ColoredFrame()
		{
		}

		public ColoredFrame(Dimensions dim, byte[] data, Color[] palette)
		{
			Dimensions = dim;
			Data = data;
			BitLength = palette.Length.GetBitLength();
			Palette = palette;

#if DEBUG
			AssertData();
#endif
		}

		public ColoredFrame(DmdFrame frame, Color color)
		{
			Dimensions = frame.Dimensions;
			Data = frame.Data;
			BitLength = frame.BitLength;
			Palette = ColorUtil.GetPalette(new[] { Colors.Black, color }, frame.NumColors);

#if DEBUG
			AssertData();
#endif
		}

		public ColoredFrame(DmdFrame frame, params Color[] palette)
		{
			Dimensions = frame.Dimensions;
			Data = frame.Data;
			BitLength = frame.BitLength;
			Palette = palette;

#if DEBUG
			AssertData();
#endif
		}

		#endregion

		#region Updates

		public ColoredFrame Update(byte[] data, Color[] palette)
		{
			Data = data;
			BitLength = palette.Length.GetBitLength();
			Palette = palette;

#if DEBUG
			AssertData();
#endif
			return this;
		}

		private ColoredFrame Update(byte[] data)
		{
			Data = data;

#if DEBUG
			AssertData();
#endif
			return this;
		}

		public void Update(ColoredFrame frame)
		{
			var data = _snapshotData.Get(frame.Data.Length);
			Buffer.BlockCopy(frame.Data, 0, data, 0, frame.Data.Length);
			base.Update(frame.Dimensions, data, frame.BitLength, frame.IsIdentifyFrame);
			var palette = _snapshotPalette.Get(frame.Palette.Length);
			Array.Copy(frame.Palette, palette, frame.Palette.Length);
			Palette = palette;

#if DEBUG
			AssertData();
#endif
		}

		#endregion

		#region Conversions

		/// <summary>
		/// Creates a new grayscale frame with the only the grayscale data and no color conversion.
		/// </summary>
		/// <returns>New DMD frame</returns>
		public DmdFrame ConvertToGray()
		{
			return FrameBufferPool.Create(Dimensions, Data, BitLength);
		}

		public DmdFrame ConvertToGray4(params byte[] mapping)
		{
			return FrameBufferPool.Create(Dimensions, FrameUtil.ConvertGrayToGray(Data, mapping), 4);
		}

#if !LIBDMD_CORE
		/// <summary>
		/// Converts this colored frame to a bitmap frame.
		/// </summary>
		/// <returns>Converted bitmap frame</returns>
		public BmpFrame ConvertToBitmap() => new BmpFrame(ConvertToBitmapWithColors());
#else
		// Cross-platform core: stub keeps the signature RenderGraph references; never reached.
		public BmpFrame ConvertToBitmap() => throw new NotSupportedException("Bitmap frames are not supported in LibDmd.Core.");
#endif

		/// <summary>
		/// Converts this colored frame to a RGB24 frame.
		/// </summary>
		/// <returns>Converted RGB24 frame</returns>
		public DmdFrame ConvertToRgb24() => FrameBufferPool.Create(Dimensions, ColorUtil.ColorizeRgb(Dimensions, Data, Palette, 3), 24);

		/// <summary>
		/// Converts this colored frame to a RGB565 frame.
		/// </summary>
		/// <returns>Converted RGB565 frame</returns>
		public DmdFrame ConvertToRgb565() => FrameBufferPool.Create(Dimensions, ColorUtil.ColorizeRgb(Dimensions, Data, Palette, 2), 16);

#if !LIBDMD_CORE
		private BitmapSource ConvertToBitmapWithColors()
		{
			var rgb24 = ColorUtil.ColorizeRgb(Dimensions, Data, Palette, 3);
			return ImageUtil.ConvertFromRgb24(Dimensions, rgb24);
		}

		/// <summary>
		/// Converts the frame with a linear color palette, for resizing purpose.
		/// </summary>
		/// <returns>Bitmap</returns>
		private BitmapSource ConvertToBitmapWithoutColors()
		{
			switch (BitLength) {
				case 2: return ImageUtil.ConvertFromGray2(Dimensions, Data, 0, 1, 1);
				case 4: return ImageUtil.ConvertFromGray4(Dimensions, Data, 0, 1, 1);
				case 6: return ImageUtil.ConvertFromGray6(Dimensions, Data, 0, 1, 1);
				default:
					throw new ArgumentException("Cannot convert frame with bit length " + BitLength);
			}
		}

		/// <summary>
		/// Converts a bitmap with a linear color palette back to gray, after resizing.
		/// </summary>
		/// <param name="bmp"></param>
		/// <returns>Gray array</returns>
		private byte[] ConvertFromBitmapWithoutColors(BitmapSource bmp)
		{
			switch (BitLength) {
				case 2: return ImageUtil.ConvertToGray2(bmp, 0, 1, out _);
				case 4: return ImageUtil.ConvertToGray4(bmp);
				case 6: return ImageUtil.ConvertToGray6(bmp);
				default:
					throw new ArgumentException("Cannot convert frame with bit length " + BitLength);
			}
		}
#endif

		#endregion

		#region Transformations

		/// <summary>
		/// Up- or downscales image, and flips if necessary.
		/// </summary>
		///
		/// <remarks>
		/// Images are actually never upscaled, if the source image is smaller than destination frame, it gets centered.
		/// Downscaling is done depending on the render graph's `Resize` setting.
		/// </remarks>
		/// <param name="renderGraph">Render graph reference to retrieve flipping and resizing config</param>
		/// <param name="dest">The destination we're transforming for.</param>
		/// <param name="targetDim">The destination dimensions we're transforming to.</param>
		/// <returns>This frame, transformed.</returns>
		public ColoredFrame Transform(RenderGraph renderGraph, IDestination dest, Dimensions targetDim)
		{
			var rotatableDest = dest as IRotatableDestination;
			int rotation = rotatableDest?.Rotation ?? 0;

			if (targetDim == Dimensions.Dynamic) {
				var multiDest = dest as IMultiSizeDestination;
				targetDim = multiDest != null ? GetTargetDimensions(multiDest) : Dimensions;
			}

			if (rotation == 0 && Dimensions == targetDim) {
				// just flip
				Data = TransformationUtil.Flip(Dimensions, BytesPerPixel, Data, renderGraph.FlipHorizontally, renderGraph.FlipVertically);
				return this;
			}

			// // if we need to scale down by factor 2, do it here more efficiently
			// if (Dimensions.IsDoubleSizeOf(targetDim) && !renderGraph.FlipHorizontally && !renderGraph.FlipVertically) {
			// 	return Update(targetDim, FrameUtil.ScaleDown(targetDim, Data));
			// }

#if !LIBDMD_CORE
			// otherwise, convert to grayscale bitmap, transform, convert back.
			var bmp = ConvertToBitmapWithoutColors();
			var transformedBmp = TransformationUtil.Transform(bmp, targetDim, renderGraph.Resize,
				renderGraph.FlipHorizontally, renderGraph.FlipVertically, rotation);

			var transformedData = ConvertFromBitmapWithoutColors(transformedBmp);
			var transformedDim = new Dimensions(transformedBmp.PixelWidth, transformedBmp.PixelHeight);

			Update(transformedDim, transformedData);

			return this;
#else
			// Cross-platform core: bitmap-based arbitrary resize isn't ported yet
			// (TransformationUtil's WPF bitmap path is excluded). Same-size and HD up-scaling
			// are handled above / by TransformHdScaling; fall back to a flip here.
			return Update(TransformationUtil.Flip(Dimensions, BytesPerPixel, Data, renderGraph.FlipHorizontally, renderGraph.FlipVertically));
#endif
		}

		/// <summary>
		/// Up-scales the frame with the given algorithm, if the destination allows it.
		/// </summary>
		/// <param name="fixedDest">The fixed destination, null if dynamic. If fixed, DmdAllowHdScaling must be true, and the dimensions must be greater or equal the double of the frame size.</param>
		/// <param name="scalerMode">If and how to scale</param>
		/// <returns>Updated frame instance</returns>
		/// <exception cref="ArgumentException"></exception>
		public new ColoredFrame TransformHdScaling(IFixedSizeDestination fixedDest, ScalerMode scalerMode)
		{

			// skip if disabled
			if (scalerMode == ScalerMode.None) {
				return this;
			}

			// if destination doesn't allow scaling (e.g. pup), return
			if (fixedDest != null && !fixedDest.DmdAllowHdScaling) {
				return this;
			}

			// if double of frame size doesn't fit into destination, return
			if (fixedDest != null && !(Dimensions * 2).FitsInto(fixedDest.FixedSize)) {
				return this;
			}

			// if source is already > 128x32, return
			if (Dimensions > Dimensions.Standard) {
				return this;
			}

			// resize
			var data = scalerMode == ScalerMode.Doubler
				? FrameUtil.ScaleDouble(Dimensions, Data, 1)
				: FrameUtil.Scale2X(Dimensions, Data, 1);

			Update(Dimensions * 2, data);
			return this;
		}

		#endregion

		#region Equality

		public override bool Equals(object obj)
		{
			if (ReferenceEquals(null, obj)) {
				return false;
			}

			if (ReferenceEquals(this, obj)) {
				return true;
			}

			if (obj.GetType() != this.GetType()) {
				return false;
			}

			return Equals(this, (ColoredFrame)obj);
		}

		public override int GetHashCode()
		{
			unchecked {
				var hashCode = Dimensions.GetHashCode();
				hashCode = (hashCode * 397) ^ BitLength;
				hashCode = (hashCode * 397) ^ (Palette != null ? Palette.GetHashCode() : 0);
				hashCode = (hashCode * 397) ^ (Data != null ? Data.GetHashCode() : 0);
				return hashCode;
			}
		}

		/// <summary>
		/// Checks whether frame data and bit length are both equal.
		/// </summary>
		/// <param name="a">First frame to compare</param>
		/// <param name="b">Second frame to compare</param>
		/// <returns>True if data and bit length are identical, false otherwise.</returns>
		private static bool Equals(ColoredFrame a, ColoredFrame b)
		{
			if (ReferenceEquals(null, a) && ReferenceEquals(null, b)) {
				return true;
			}
			if (ReferenceEquals(null, a)) {
				return false;
			}
			if (ReferenceEquals(null, b)) {
				return false;
			}
			if (ReferenceEquals(a, b)) {
				return true;
			}
			return a.Dimensions == b.Dimensions
				   && PaletteEquals(a.Palette, b.Palette)
				   && FrameUtil.CompareBuffersFast(a.Data, b.Data);
		}

		private static bool PaletteEquals(IReadOnlyList<Color> a, IReadOnlyList<Color> b)
		{
			if (ReferenceEquals(null, a) && ReferenceEquals(null, b)) {
				return true;
			}
			if (ReferenceEquals(null, a)) {
				return false;
			}
			if (ReferenceEquals(null, b)) {
				return false;
			}
			if (ReferenceEquals(a, b)) {
				return true;
			}
			if (a.Count != b.Count) {
				return false;
			}

			for (var i = 0; i < a.Count; i++) {
				if (a[i] != b[i]) {
					return false;
				}
			}
			return true;
		}

		bool IEqualityComparer<ColoredFrame>.Equals(ColoredFrame x, ColoredFrame y) => Equals(x, y);
		int IEqualityComparer<ColoredFrame>.GetHashCode(ColoredFrame obj) => obj.GetHashCode();

		#endregion

		#region Overrides

		public new object Clone()
		{
			var copy = new ColoredFrame(Dimensions, Data, Palette) { IsBorrowed = IsBorrowed };
			copy.Update(Dimensions, Data, BitLength, IsIdentifyFrame);
			return copy;
		}

		public override string ToString()
		{
			var sb = new StringBuilder();
			sb.AppendLine($"Colored Frame {Dimensions}@{BitLength}, {Palette.Length} colors ({Data.Length} bytes):");
			if (BitLength <= 4) {
				for (var y = 0; y < Dimensions.Height; y++) {
					for (var x = 0; x < Dimensions.Width; x++) {
						sb.Append(Data[y * Dimensions.Width + x].ToString("X"));
					}
					sb.AppendLine();
				}

			} else if (BitLength <= 8) {
				for (var y = 0; y < Dimensions.Height; y++) {
					for (var x = 0; x < Dimensions.Width; x++) {
						sb.Append(Data[y * Dimensions.Width + x].ToString("X2") + " ");
					}
					sb.AppendLine();
				}
			} else {
				throw new ArgumentException("Cannot print frame with bit length " + BitLength);
			}

			sb.AppendLine("Palette: [");
			sb.Append(string.Join(", ", Palette.Select(c => c.ToString())));
			sb.AppendLine("]");

			return sb.ToString();
		}

		#endregion
	}
}
