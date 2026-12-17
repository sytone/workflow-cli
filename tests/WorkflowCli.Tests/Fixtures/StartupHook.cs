using System.Globalization;
using System.Runtime.InteropServices;

/// <summary>Injects isolated native SQLite faults into a test-owned CLI process without production fault switches.</summary>
public static class StartupHook
{
    /// <summary>Names the child-only environment setting identifying a disposable database's page-limit control file.</summary>
    public const string PageLimitVariable = "WORKFLOW_CLI_TEST_PAGE_LIMIT";
    /// <summary>Names the child-only setting identifying a database in which to hold an uncommitted transaction.</summary>
    public const string TransactionVariable = "WORKFLOW_CLI_TEST_TRANSACTION";
    private static readonly Extension ConfigureConnection = LimitConnection;
    private static string? pageLimit;

    /// <summary>Registers a real SQLite connection initializer or holds a real uncommitted write before CLI startup.</summary>
    public static void Initialize()
    {
        pageLimit = Environment.GetEnvironmentVariable(PageLimitVariable);
        if (pageLimit is not null && AutoExtension(ConfigureConnection) != 0)
            throw new InvalidOperationException("Cannot register the isolated SQLite page limit.");
        if (Environment.GetEnvironmentVariable(TransactionVariable) is { } database)
        {
            var result = Open(database, out var connection, 0x10002, IntPtr.Zero);
            if (result != 0) throw new InvalidOperationException($"Cannot open the transaction fixture: SQLite {result}.");
            Execute(connection, "PRAGMA journal_mode=DELETE; PRAGMA cache_size=1; BEGIN IMMEDIATE; " +
                "UPDATE CliDefinitions SET Json=replace(hex(zeroblob(131072)),'0','x');");
            File.WriteAllText(database + ".transaction-ready", "uncommitted");
            Thread.Sleep(Timeout.Infinite);
        }
    }

    /// <summary>Applies the test quota only to the exact disposable database selected by the child environment.</summary>
    private static int LimitConnection(IntPtr connection, IntPtr error, IntPtr api)
    {
        try
        {
            var path = Marshal.PtrToStringUTF8(DatabaseFileName(connection, "main"));
            if (pageLimit is null || path is null || !File.Exists(pageLimit) ||
                !string.Equals(Path.GetFullPath(path), Path.Combine(Path.GetDirectoryName(pageLimit)!, "workflow.db"), StringComparison.OrdinalIgnoreCase))
                return 0;
            using var reader = new StreamReader(new FileStream(pageLimit, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            var pages = int.Parse(reader.ReadToEnd(), CultureInfo.InvariantCulture);
            if (pages <= 0) throw new ArgumentOutOfRangeException(nameof(pages));
            // This runs during sqlite3_open_v2, before the managed provider can handle lock contention.
            var result = BusyTimeout(connection, 3000);
            if (result != 0) return result;
            try { return Exec(connection, $"PRAGMA max_page_count={pages}", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero); }
            finally { BusyTimeout(connection, 0); }
        }
        catch (FileNotFoundException) when (!File.Exists(pageLimit))
        {
            // Removing the control file deliberately disables the quota while workers may still open connections.
            return 0;
        }
        catch (Exception failure) when (failure is not OutOfMemoryException and not StackOverflowException)
        {
            Console.Error.WriteLine($"SQLite fault fixture failed: {failure}");
            return 1;
        }
    }

    /// <summary>Fails explicitly if the transaction fixture cannot establish its intended native write state.</summary>
    private static void Execute(IntPtr connection, string sql)
    {
        var result = Exec(connection, sql, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (result != 0) throw new InvalidOperationException($"Transaction fixture failed with SQLite {result}.");
    }

    /// <summary>Matches SQLite's auto-extension entry point while retaining its managed callback for the process lifetime.</summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Extension(IntPtr connection, IntPtr error, IntPtr api);

    /// <summary>Registers an initializer on every future connection within this test-owned process only.</summary>
    [DllImport("e_sqlite3", EntryPoint = "sqlite3_auto_extension", CallingConvention = CallingConvention.Cdecl)]
    private static extern int AutoExtension(Extension extension);

    /// <summary>Identifies the native connection before applying a quota to avoid affecting any unrelated file.</summary>
    [DllImport("e_sqlite3", EntryPoint = "sqlite3_db_filename", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr DatabaseFileName(IntPtr connection, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    /// <summary>Executes genuine SQLite operations, including page-limit enforcement and an uncommitted transaction.</summary>
    [DllImport("e_sqlite3", EntryPoint = "sqlite3_exec", CallingConvention = CallingConvention.Cdecl)]
    private static extern int Exec(IntPtr connection, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, IntPtr callback, IntPtr argument, IntPtr error);

    /// <summary>Lets quota setup wait briefly for SQLite's background writers without altering normal provider behavior.</summary>
    [DllImport("e_sqlite3", EntryPoint = "sqlite3_busy_timeout", CallingConvention = CallingConvention.Cdecl)]
    private static extern int BusyTimeout(IntPtr connection, int milliseconds);

    /// <summary>Opens the already-created disposable database with read/write and serialized-connection flags.</summary>
    [DllImport("e_sqlite3", EntryPoint = "sqlite3_open_v2", CallingConvention = CallingConvention.Cdecl)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr connection, int flags, IntPtr vfs);
}
