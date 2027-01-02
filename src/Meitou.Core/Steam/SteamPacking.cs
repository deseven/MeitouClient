namespace Meitou.Steam;

/// <summary>
/// The struct packing of Steam's callback structs: the SDK packs them to 4 bytes on Linux and macOS and to 8 on Windows, so a struct with a 64-bit field
/// after a 32-bit one is smaller there (<c>VALVE_CALLBACK_PACK_SMALL</c> and <c>_LARGE</c> in <c>steamclientpublic.h</c>).
/// </summary>
internal static class SteamPacking
{
    /// <summary>
    /// <paramref name="small"/> where the SDK packs to 4 bytes, <paramref name="large"/> on Windows.
    /// </summary>
    public static int Pick(int small, int large) => OperatingSystem.IsWindows() ? large : small;
}
