namespace Island.Core.Utilities;

/// <summary>Keeps a copy of a data file that could not be read, before it gets overwritten.</summary>
public static class DamagedFile
{
    public static void Preserve(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Copy(path, $"{path}.damaged-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true);
        }
        catch
        {
            // Best effort only: never block startup over a backup.
        }
    }
}
