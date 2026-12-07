namespace XM5Switcher;

/// <summary>Appends timestamped lines to xm5switcher.log next to the exe.</summary>
internal static class Log
{
    static readonly object Gate = new();
    static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "xm5switcher.log");

    public static void Write(string msg)
    {
        try
        {
            lock (Gate)
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {msg}{Environment.NewLine}");
        }
        catch { }
    }
}
