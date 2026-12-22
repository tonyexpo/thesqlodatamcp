namespace TheSqlODataMcp.Web.Hosting.Security;

/// <summary>
/// Holds an exclusive lock on <c>&lt;control store&gt;.lock</c> for the life of the process. v1 is single-instance (SQLite,
/// one signing key set, one catalog activator); a second process on the same store would race on key creation, migration and
/// activation, so it is refused with a clear reason instead.
/// </summary>
public sealed class ControlStoreInstanceLock : IDisposable
{
    private readonly object gate = new();
    private FileStream? held;

    /// <summary>
    /// Takes the lock (idempotent within the process). Every service that touches the control store, the key initializer and the
    /// catalog startup alike, acquires it first, so a second process never migrates or activates under the first one.
    /// </summary>
    public void Acquire(string controlStorePath)
    {
        lock (gate)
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
    }

    public void Dispose()
    {
        lock (gate)
        {
            held?.Dispose();
            held = null;
        }
    }
}
