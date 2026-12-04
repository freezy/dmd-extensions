using System;
#if !LIBDMD_CORE
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows;
using System.Windows.Media.Imaging;
#endif
using LibDmd.Common;
using LibDmd.Output;
#if !LIBDMD_CORE
using Point = System.Drawing.Point;
using ResizeMode = LibDmd.Input.ResizeMode;
#endif

namespace LibDmd.Frame
{
#if !LIBDMD_CORE
	public class BmpFrame : BaseFrame, ICloneable
	{
		public BitmapSource Bitmap;

		public BmpFrame()
		{
		}

		public BmpFrame(BitmapSource bitmap)
		{
			Bitmap = bitmap;
			Dimensions = bitmap.Dimensions();
		}
		public BmpFrame(BitmapSource bitmap, Dimensions dim)
		{
			Bitmap = bitmap;
			Dimensions = dim;
		}

		public BmpFrame Update(BitmapSource bmp)
		{
			Bitmap = bmp;
			Dimensions = bmp.Dimensions();
			return this;
		}

		private BmpFrame Update(Dimensions dimensions, byte[] data)
		{
			Dimensions = dimensions;
			Bitmap = ImageUtil.ConvertFromRgb24(Dimensions, data);
			return this;
		}

		// public DmdFrame ConvertToGray2() => ImageUtil.ConvertToGray2(Bitmap);
		//
		// public DmdFrame ConvertToGray4() => ImageUtil.ConvertToGray4(Bitmap);
		//

		/// <summary>
		/// Converts this bitmap frame to an RGB24 frame.
		/// </summary>
		/// <returns>RGB24 frame</returns>
		public DmdFrame ConvertToRgb24() => new DmdFrame(Dimensions, ImageUtil.ConvertToRgb24(Bitmap), 24);

		/// <summary>
		/// Converts this bitmap frame to an RGB2565frame.
		/// </summary>
		/// <returns>RGB565 frame</returns>
		public DmdFrame ConvertToRgb565() => new DmdFrame(Dimensions, ImageUtil.ConvertToRgb565(Bitmap), 16);

		/// <summary>
		/// Converts this bitmap frame to a gray2 frame.
		/// </summary>
		/// <returns>Gray2 frame</returns>
		public DmdFrame ConvertToGray2() => new DmdFrame(Dimensions, ImageUtil.ConvertToGray2(Bitmap, 0, 1, out _), 2);

		/// <summary>
		/// Converts this bitmap frame to a gray4 frame.
		/// </summary>
		/// <returns>Gray4 frame</returns>
		public DmdFrame ConvertToGray4() => new DmdFrame(Dimensions, ImageUtil.ConvertToGray4(Bitmap), 4);

		public BmpFrame Transform(RenderGraph renderGraph, IDestination dest, Dimensions targetDim)
		{
			var rotatableDest = dest as IRotatableDestination;
			int rotation = rotatableDest?.Rotation ?? 0;

			if (targetDim == Dimensions.Dynamic) {
				var multiDest = dest as IMultiSizeDestination;
				targetDim = multiDest != null ? GetTargetDimensions(multiDest) : Dimensions;
			}

			if (rotation == 0 && targetDim == Dimensions && !renderGraph.FlipHorizontally && !renderGraph.FlipVertically) {
				return this;
			}
			return Transform(targetDim, renderGraph.Resize, renderGraph.FlipHorizontally, renderGraph.FlipVertically, rotation);
		}

		private BmpFrame Transform(Dimensions dim, ResizeMode resize, bool flipHorizontally, bool flipVertically, int rotation)
		{
			Bitmap = TransformationUtil.Transform(Bitmap, dim, resize, flipHorizontally, flipVertically, rotation);
			Dimensions = Bitmap.Dimensions();
			return this;
		}

		/// <summary>
		/// Up-scales the frame with the given algorithm, if the destination allows it.
		/// </summary>
		/// <param name="fixedDest">The fixed destination, null if dynamic. If fixed, DmdAllowHdScaling must be true, and the dimensions must be greater or equal the double of the frame size.</param>
		/// <param name="scalerMode">If and how to scale</param>
		/// <returns>Updated frame instance</returns>
		/// <exception cref="ArgumentException"></exception>
		public BmpFrame TransformHdScaling(IFixedSizeDestination fixedDest, ScalerMode scalerMode)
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

			return TransformHdScaling(scalerMode);
		}

		private BmpFrame TransformHdScaling(ScalerMode scalerMode)
		{
			switch (scalerMode) {
				case ScalerMode.None:
					return this;

				case ScalerMode.Doubler:
					return Update(Dimensions * 2, FrameUtil.ScaleDouble(Dimensions, ConvertToRgb24().Data, 3));

				case ScalerMode.Scale2x:
					return Update(Dimensions * 2, FrameUtil.Scale2X(Dimensions, ConvertToRgb24().Data, 3));

				default:
					throw new ArgumentOutOfRangeException(nameof(scalerMode), scalerMode, null);
			}
		}

		public Bitmap GetBitmap()
		{
			Bitmap bmp = new Bitmap(Bitmap.PixelWidth, Bitmap.PixelHeight, PixelFormat.Format32bppPArgb);
			BitmapData data = bmp.LockBits(new Rectangle(Point.Empty, bmp.Size), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
			Bitmap.CopyPixels(Int32Rect.Empty, data.Scan0, data.Height * data.Stride, data.Stride);
			bmp.UnlockBits(data);
			return bmp;
		}

		public object Clone() => this; // doesn't need cloning (and will crash with InvalidOperationException when not created on main thread)

		public override string ToString() => ConvertToRgb24().ToString();
	}
#else
		/// <summary>
		/// Cross-platform (LibDmd.Core) compile-stub for <see cref="BmpFrame"/>.
		///
		/// The WPF/<c>System.Drawing</c> bitmap pipeline isn't ported. No core source or
		/// destination implements <c>IBitmapSource</c>/<c>IBitmapDestination</c>, so the
		/// RenderGraph branches that would call these methods are dead (the <c>as</c> casts
		/// are always null). The signatures are kept so RenderGraph compiles unchanged; the
		/// bodies throw to make any accidental use obvious.
		/// </summary>
		public class BmpFrame : BaseFrame, ICloneable
	{
		private const string NotSupported = "Bitmap frames are not supported in LibDmd.Core (no bitmap source/destination is wired up).";

		public DmdFrame ConvertToRgb24() => throw new NotSupportedException(NotSupported);
		public DmdFrame ConvertToRgb565() => throw new NotSupportedException(NotSupported);
		public DmdFrame ConvertToGray2() => throw new NotSupportedException(NotSupported);
		public DmdFrame ConvertToGray4() => throw new NotSupportedException(NotSupported);

		public BmpFrame Transform(RenderGraph renderGraph, IDestination dest, Dimensions targetDim)
			=> throw new NotSupportedException(NotSupported);

		public BmpFrame TransformHdScaling(IFixedSizeDestination fixedDest, ScalerMode scalerMode)
			=> throw new NotSupportedException(NotSupported);

		public object Clone() => this;
	}
#endif
}
