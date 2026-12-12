namespace AegisSync.Cli.Commands;

// Binds CLI arguments for pairing and translates the result to console output and an exit code.
public static class PairingCommand
{
    public static Command Build()
    {
        var cmd = new Command("pairing", "Trusted endpoint pairing helpers.");
        cmd.Add(BuildGenerateKey());
        return cmd;
    }

    private static Command BuildGenerateKey()
    {
        var bytesOption = new Option<int>("--bytes", [])
        {
            Description = "Number of random key bytes to generate.",
            DefaultValueFactory = _ => 32
        };

        var cmd = new Command("generate-key", "Generate a base64 pairing key for orchestrator/endpoint service configuration.");
        cmd.Add(bytesOption);
        cmd.SetAction((ParseResult pr) =>
        {
            var count = pr.GetRequiredValue(bytesOption);
            if (count < 32)
            {
                Console.Error.WriteLine("--bytes must be at least 32.");
                return 1;
            }

            var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(count);
            Console.WriteLine($"base64:{Convert.ToBase64String(bytes)}");
            return 0;
        });
        return cmd;
    }
}
