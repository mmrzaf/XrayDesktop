using System.Runtime.CompilerServices;

namespace XrayDesktop.Checks;

// The assertions and fixtures every check file uses.
internal static class Check
{
    internal static void Assert(bool condition, [CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        if (!condition) throw new InvalidOperationException($"Assertion failed: {expression}");
    }

    internal static T Throws<T>(Action run) where T : Exception
    {
        try { run(); } catch (T ex) { return ex; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    // Spaces and non-ASCII on purpose: ordinary user folders have both.
    internal static void WithDirectory(Action<string> run)
    {
        var path = Path.Combine(Path.GetTempPath(), $"Xray Desktop – {Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        Exception? failure = null;
        try { run(path); }
        catch (Exception ex) { failure = ex; throw; }
        finally
        {
            try { Directory.Delete(path, recursive: true); }
            catch (Exception cleanup) when (failure is not null)
            { throw new AggregateException("Fixture and temporary-directory cleanup both failed.", failure, cleanup); }
        }
    }
}
