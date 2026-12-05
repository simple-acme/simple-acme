namespace PKISharp.WACS.Configuration.Arguments
{
    public class AccountArguments : BaseArguments
    {
        public const string Escaping = "To escape an argument starting with a special character like `-foo`, use `--name=-foo`. " +
            "On PowerShell 7 you can also use `--name '\"-foo\"'` or `--name ``\"-foo``\"`. " +
            "On PowerShell 5 you can also use `--name '\\\"-foo\\\"'`. " +
            "In the regular terminal can use `--name \"\\\"-foo\\\"\"` or `--name \\\"-foo\\\"`. ";

        public override string Name => "Account";

        [CommandLine(Description = "Accept the ACME terms of service.")]
        public bool AcceptTos { get; set; }

        [CommandLine(Description = "Email address to link to your ACME account.")]
        public string? EmailAddress { get; set; }

        [CommandLine(Name = "eab-key-identifier", Description = "Key identifier to use for external account binding.")]
        public string? EabKeyIdentifier { get; set; }

        [CommandLine(Name = "eab-key", Description = "Key to use for external account binding. Must be base64url encoded. " + Escaping, Secret = true)]
        public string? EabKey { get; set; }

        [CommandLine(Name = "eab-algorithm", Description = "Algorithm to use for external account binding. Valid values are `HS256` (default), `HS384`, and `HS512`.")]
        public string? EabAlgorithm { get; set; }

        [CommandLine(Description = "Optionally provide a name for the account. Using different names for different renewals enables you to managed multiple accounts for a single ACME endpoint. Unless you have a specific need to do this, we recommend to not use this.")]
        public string? Account { get; set; }
    }
}