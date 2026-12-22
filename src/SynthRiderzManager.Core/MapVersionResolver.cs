namespace SynthRiderzManager.Core
{
    public enum MapVersionSource
    {
        None,
        SiteApi,
        FileName,
        Cdn,
    }

    public readonly record struct MapVersionResolution(
        int? SiteVersion,
        int? FileVersion,
        int? CdnVersion,
        int? EffectiveVersion,
        MapVersionSource Source)
    {
        public bool HasVersion => EffectiveVersion.HasValue;
    }

    /// <summary>
    /// Resolves the version shown in a song marker. The site API is authoritative for the
    /// current file; archived and draft files fall back to their local or CDN filename.
    /// </summary>
    public static class MapVersionResolver
    {
        public static MapVersionResolution Resolve(
            int? siteVersion,
            string? fileName,
            int? cdnVersion = null,
            bool isCurrentApiFile = false)
        {
            int? site = siteVersion is > 0 ? siteVersion : null;
            int? file = MapVersionHelper.GetFileVersion(fileName ?? "");
            int? cdn = cdnVersion is > 0 ? cdnVersion : null;

            if (isCurrentApiFile && site.HasValue)
            {
                return new MapVersionResolution(site, file, cdn, site, MapVersionSource.SiteApi);
            }

            if (file.HasValue)
            {
                return new MapVersionResolution(site, file, cdn, file, MapVersionSource.FileName);
            }

            if (cdn.HasValue)
            {
                return new MapVersionResolution(site, file, cdn, cdn, MapVersionSource.Cdn);
            }

            return new MapVersionResolution(site, file, cdn, null, MapVersionSource.None);
        }
    }
}
