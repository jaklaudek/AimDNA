namespace AimDNA.Starter;

/// <summary>
/// Converts <see cref="RawInputInterop.RAWMOUSE"/> into movement deltas.
/// Many FPS games use <see cref="RawInputInterop.MOUSE_MOVE_ABSOLUTE"/> while the Windows cursor stays centered;
/// in that case <see cref="RawInputInterop.RAWMOUSE.lLastX"/>/<c>lLastY</c> are normalized positions — we derive deltas between samples.
/// </summary>
internal static class RawMouseDeltas
{
    private const ushort MouseMoveAbsolute = 0x0001;

    public static void GetMovementDeltas(
        in RawInputInterop.RAWMOUSE mouse,
        ref int prevAbsX,
        ref int prevAbsY,
        out int deltaX,
        out int deltaY)
    {
        if ((mouse.usFlags & MouseMoveAbsolute) != 0)
        {
            var x = mouse.lLastX;
            var y = mouse.lLastY;

            if (prevAbsX >= 0 && prevAbsY >= 0)
            {
                deltaX = x - prevAbsX;
                deltaY = y - prevAbsY;
            }
            else
            {
                deltaX = 0;
                deltaY = 0;
            }

            prevAbsX = x;
            prevAbsY = y;
            return;
        }

        prevAbsX = -1;
        prevAbsY = -1;
        deltaX = mouse.lLastX;
        deltaY = mouse.lLastY;
    }

    public static void Reset(ref int prevAbsX, ref int prevAbsY)
    {
        prevAbsX = -1;
        prevAbsY = -1;
    }
}
