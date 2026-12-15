namespace PowerX.Core.Diagnostics;

/// <summary>
/// Plain-language text for a file that could not be saved. The usual case is a CSV export over a
/// file that is still open in Excel, which holds it with an exclusive lock: Windows reports that
/// as a sharing violation, whose own message ("The process cannot access the file because it is
/// being used by another process") does not tell the user what to do.
/// </summary>
public static class FileSaveErrors
{
    // HRESULT_FROM_WIN32(ERROR_SHARING_VIOLATION) and HRESULT_FROM_WIN32(ERROR_LOCK_VIOLATION).
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);

    /// <summary>True when <paramref name="ex"/> is the file being held open by another program.</summary>
    public static bool IsFileInUse(Exception ex) =>
        ex is IOException && ex.HResult is SharingViolation or LockViolation;

    /// <summary>
    /// "Could not save the CSV: …" for <paramref name="ex"/>. <paramref name="what"/> names the
    /// file ("the CSV", "the report").
    /// </summary>
    public static string Describe(Exception ex, string what = "the CSV")
    {
        string head = $"Could not save {what}: ";
        if (IsFileInUse(ex))
            return head + "the file is open in another program (Excel?). Close it and try again.";
        string message = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message.Trim();
        return ex switch
        {
            UnauthorizedAccessException => head + message + " Pick a folder you can write to, or check that the file is not read-only.",
            _ => head + message,
        };
    }
}
