namespace Gtnh;

// Pause only at task checkpoints. Cancellation also wakes a paused worker.
public sealed class UpdateControl
{
    public const int BufferSize=64*1024;
    private readonly ManualResetEventSlim ready=new(true);
    public bool Paused=>!ready.IsSet;
    public void Pause(bool pause) { if(pause)ready.Reset(); else ready.Set(); }

    public void Check(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ready.IsSet) ready.Wait(token);
    }
}
