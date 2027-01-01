using Conduit.Server;
using Conduit.Server.Commands;

return args.Length == 0
    ? await ServerApp.RunAsync()
    : await new CommandLine(Console.Out, Console.Error, PasswordInput.Read, ServerConfig.LoadConnectionString).RunAsync(args);
