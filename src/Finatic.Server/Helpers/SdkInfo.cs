// Hand-written (not generated).
#nullable enable

namespace Finatic.Server
{
    /// <summary>SDK identity sent as <c>X-Finatic-SDK: Finatic.Server/&lt;version&gt;</c>.</summary>
    public static class SdkInfo
    {
        /// <summary>SDK release. scripts/set_version.sh keeps it equal to the package version.</summary>
        public const string Version = "0.10.0";

        /// <summary>NuGet package id.</summary>
        public const string Name = "Finatic.Server";

        /// <summary>Header carrying the SDK identity. It contains no user data.</summary>
        public const string HeaderName = "X-Finatic-SDK";

        /// <summary><c>Finatic.Server/&lt;version&gt;</c>.</summary>
        public const string HeaderValue = Name + "/" + Version;
    }
}
