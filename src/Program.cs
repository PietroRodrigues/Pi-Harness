// Composition Root do Pi.Harness. Um único PiRuntime atende supervisão da TUI,
// serviço local (--serve) e ponte stdio (--bridge stdio).
using Pi.Harness.Configuration;
using Pi.Harness.Process;

EnvFileLoader.Load();

var cli = CliArgumentsParser.Parse(args);
var runtime = new PiRuntime(cli);
return await runtime.RunAsync();
