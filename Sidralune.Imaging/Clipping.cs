namespace Sidralune.Imaging
{
    /// <summary>
    /// Pixels at full scale (clipped): their brightness was more than the camera or the file could hold, so their
    /// detail is lost. Dark subtraction and stacking keep them at full scale, so they still show as clipped.
    /// </summary>
    public static class Clipping
    {
        /// <summary>The level counted as clipped, a little under 1 so 8-bit 255 and values rounded near it count.</summary>
        public const float Level = 0.998f;
    }
}
