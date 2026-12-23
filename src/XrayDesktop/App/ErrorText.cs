namespace XrayDesktop.App;

// Failures are worded for the user where they are raised. Only errors that come
// from Windows itself need advice added.
internal static class ErrorText
{
    internal static string Describe(Exception ex) => ex is UnauthorizedAccessException
        ? $"{ex.Message} Move the app to a folder you own, such as Documents, or close the program that is using the file."
        : ex.Message;
}
