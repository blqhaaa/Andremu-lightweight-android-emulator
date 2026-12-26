namespace Andremu;

internal static class PlayerTests
{
    internal static void Run()
    {
        if (PlayerWindow.FocusedPackage(" mCurrentFocus=Window{7aa u0 com.example.app/.Main}") != "com.example.app"
            || PlayerWindow.FocusedPackage("mCurrentFocus=Window{0 u0 com.test;quit/.Main}") != null)
            throw new Exception("Invalid focused package parsing.");
        const string sample = "---PROFILEDATA---\nFlags,IntendedVsync,FrameCompleted,\n0,1,100000000,\n1,2,140000000,\n0,3,150000000,\n0,4,200000000,\n---PROFILEDATA---";
        if (PlayerWindow.FrameRate(sample,100000000).Fps != 20 ||
            PlayerWindow.FrameRate(sample,0).Fps != null ||
            PlayerWindow.FrameRate(sample,200000000).Fps != null ||
            PlayerWindow.FrameRate("unknown format",1).Fps != null)
            throw new Exception("Frame timing, missing sample or stale output.");
    }
}
