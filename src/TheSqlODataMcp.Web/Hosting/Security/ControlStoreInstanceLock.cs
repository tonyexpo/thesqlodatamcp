namespace TheSqlODataMcp.Web.Hosting.Security;

/// <summary>
/// Holds an exclusive lock on <c>&lt;control store&gt;.lock</c> for the life of the process. v1 is single-instance (SQLite,
/// one signing key set, one catalog activator); a second process on the same store would race on key creation and
/// activation, so it is refused with a clear reason instead.
/// </summary>
public sealed class ControlStoreInstanceLock : IDisposable
{
    private FileStream? held;

    public void Acquire(string controlStorePath)
    {
        if (held is not null)
        {
            return;
        }

        var path = controlStorePath + ".lock";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            held = new FileStream(path, options);
        }
        catch (IOException) when (File.Exists(path))
        {
            throw new ControlStoreInUseException();
        }
    }

    public void Dispose()
    {
        held?.Dispose();
        held = null;
    }
}
