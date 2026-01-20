namespace StonksBot.Discord;

public sealed class DiscordReadySignal
{
    private readonly TaskCompletionSource _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Ready => _tcs.Task;

    public void SetReady()
    {
        _tcs.TrySetResult();
    }
}
