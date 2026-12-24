using System.Runtime.InteropServices;

namespace SpectrumAnalyzer.Native;

/// <summary>Finds libraries that have no installer of their own.</summary>
internal static class LibraryFiles
{
    /// <summary>Looks in native\<paramref name="folder"/> of the program, on the search path of Windows, and in SDRangel, which brings them all.</summary>
    public static bool TryLoad(string folder, string[] names, out nint library)
    {
        string[] places =
        [
            Path.Combine(AppContext.BaseDirectory, "native", folder),
            "",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SDRangel"),
            Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "SDRangel"),
        ];
        foreach (string place in places)
        {
            foreach (string name in names)
            {
                string path = Path.Combine(place, name);
                if (place != "" && !File.Exists(path)) continue;
                if (NativeLibrary.TryLoad(path, out library)) return true;
            }
        }
        library = 0;
        return false;
    }
}
