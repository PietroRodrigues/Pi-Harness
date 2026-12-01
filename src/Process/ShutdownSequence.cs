// Sequência única de encerramento do runtime. Cada etapa roda mesmo se a
// anterior falhar, para nunca deixar turno, sessão, conexão ou processo preso.
namespace Pi.Harness.Process;

public sealed class ShutdownSequence(
    params (string Name, Func<Task> Step)[] steps)
{
    public async Task RunAsync(Action<string, Exception>? onError = null)
    {
        foreach (var (name, step) in steps)
        {
            try
            {
                await step();
            }
            catch (Exception ex)
            {
                onError?.Invoke(name, ex);
            }
        }
    }
}
