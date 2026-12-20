using LibDmd.Frame;

namespace LibDmd.Output
{
	/// <summary>
	/// Output devices implementing this interface may require that
	/// the source be rotated before rendering.
	/// </summary>
	public interface IRotatableDestination : IDestination
	{
		/// <summary>
		/// Rotate the source clockwise <param>rotation</param> degrees before
		/// rendering to this destination.
		/// </summary>
		int rotation;
	}
}
