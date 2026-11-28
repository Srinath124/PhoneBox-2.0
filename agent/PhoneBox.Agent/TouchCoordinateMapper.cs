namespace PhoneBox.Agent;

public static class TouchCoordinateMapper
{
    public static (int x, int y) Map(float nx, float ny, int dispW, int dispH, int rotation)
    {
        return rotation switch
        {
            0 => ((int)(nx * dispW), (int)(ny * dispH)),
            90 => ((int)((1 - ny) * dispH), (int)(nx * dispW)),
            180 => ((int)((1 - nx) * dispW), (int)((1 - ny) * dispH)),
            270 => ((int)(ny * dispH), (int)((1 - nx) * dispW)),
            _ => ((int)(nx * dispW), (int)(ny * dispH)),
        };
    }
}
