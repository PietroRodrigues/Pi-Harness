// Testes para o Job Object (Windows) e a sequência de shutdown.
using System.Diagnostics;
using Pi.Harness.Process;
using Xunit;

namespace Pi.Bridge.Tests;

public class ProcessJobTests
{
    [Fact]
    public void CreateForCurrentProcess_NoThrow()
    {
        // Fora do Windows retorna null; no Windows retorna o job.
        var job = ProcessJob.CreateForCurrentProcess();

        if (OperatingSystem.IsWindows())
        {
            Assert.NotNull(job);
            job.Dispose();
        }
        else
        {
            Assert.Null(job);
        }
    }

    [Fact]
    public void Assign_NonExistentProcess_False()
    {
        var job = ProcessJob.CreateForCurrentProcess();
        if (job is null)
        {
            // No Windows sempre cria; fora dele é no-op.
            Assert.Null(job);
            return;
        }

        using var proc = Process.Start(new ProcessStartInfo("cmd", "/c exit 0")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        proc.WaitForExit();

        var result = job.Assign(proc);
        Assert.False(result);

        job.Dispose();
    }

    [Fact]
    public void Dispose_AfterDispose_NoThrow()
    {
        var job = ProcessJob.CreateForCurrentProcess();
        if (job is not null)
        {
            job.Dispose();
            job.Dispose(); // Segunda vez não deve lançar.
        }
    }
}

public class ShutdownSequenceTests
{
    [Fact]
    public async Task RunAsync_ExecutaTodasEtapas()
    {
        var order = new List<string>();

        var sequence = new ShutdownSequence(
            ("step1", async () => { await Task.Yield(); order.Add("1"); }),
            ("step2", async () => { await Task.Yield(); order.Add("2"); }),
            ("step3", async () => { await Task.Yield(); order.Add("3"); }));

        await sequence.RunAsync();

        Assert.Equal(["1", "2", "3"], order);
    }

    [Fact]
    public async Task RunAsync_ContinuaAposErro()
    {
        var order = new List<string>();
        var errors = new List<string>();

        var sequence = new ShutdownSequence(
            ("step1", async () => { await Task.Yield(); order.Add("1"); }),
            ("stepFail", async () => { await Task.Yield(); throw new InvalidOperationException("fail"); }),
            ("step2", async () => { await Task.Yield(); order.Add("2"); }));

        await sequence.RunAsync((_, ex) => errors.Add(ex.Message));

        Assert.Equal(["1", "2"], order);
        Assert.Single(errors);
        Assert.Contains("fail", errors[0]);
    }

    [Fact]
    public async Task RunAsync_ErroEmTodasEtapas_TodasExecutam()
    {
        var count = 0;
        var errors = 0;

        var sequence = new ShutdownSequence(
            ("e1", async () => { await Task.Yield(); count++; throw new Exception("1"); }),
            ("e2", async () => { await Task.Yield(); count++; throw new Exception("2"); }),
            ("e3", async () => { await Task.Yield(); count++; throw new Exception("3"); }));

        await sequence.RunAsync((_, _) => errors++);

        Assert.Equal(3, count);
        Assert.Equal(3, errors);
    }
}