namespace NMSL.Shared
{
    /// <summary>
    /// Platform package versions. Client reports <see cref="Client"/> on login;
    /// the server offers a new zip when its published client package differs.
    /// Keep in sync with <c>version.txt</c> written next to published binaries.
    /// </summary>
    public static class AppVersions
    {
        /// <summary>Desktop client + updater package version.</summary>
        public const string Client = "0.9.2";

        /// <summary>Default fallback when a nearby folder has no version.txt.</summary>
        public const string DefaultPackage = Client;
    }
}
