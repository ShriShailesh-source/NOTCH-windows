using System.Diagnostics;
using System.IO.Pipes;

namespace Island.Bridge;

/// <summary>Asks the user through ISLAND if the agent may go on, and waits for the answer.</summary>
internal static class Question
{
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(59); // Claude gives up after an hour

    /// <summary>False when ISLAND was not reached. No answer means the one given in the agent's own window counts.</summary>
    public static bool Ask(byte[] envelope, int[] ancestors, out string? answer)
    {
        answer = null;
        // Only the user's own programs may answer
        using var pipe = new NamedPipeClientStream(".", "ISLAND_Intelligence_Question", PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            pipe.Connect(300);
            pipe.Write([.. envelope, (byte)'\n']);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }

        var reply = new byte[1];
        var heard = pipe.ReadAsync(reply, 0, 1);
        // With the agent gone nobody needs the answer. The nearest two are its shell and the agent itself
        var ends = ancestors.Take(2).Select(EndOf).Append(Task.Delay(Longest)).Append(heard).ToArray();
        try
        {
            if (Task.WaitAny(ends) == ends.Length - 1 && heard.Result == 1)
                answer = reply[0] switch { (byte)'a' => "allow", (byte)'d' => "deny", _ => null };
        }
        catch (AggregateException) { } // ISLAND was closed
        return true;
    }

    private static Task EndOf(int pid)
    {
        try { return Process.GetProcessById(pid).WaitForExitAsync(); }
        catch (ArgumentException) { return Task.CompletedTask; }
        catch (Exception) { return Task.Delay(Timeout.Infinite); }
    }
}
