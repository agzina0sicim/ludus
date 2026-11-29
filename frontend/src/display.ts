type DisplaySettings = { shortDateFormat: string; longDateFormat: string; use12HourTime: boolean };
let displaySettings: DisplaySettings = {
    shortDateFormat: 'dd.MM.yyyy',
    longDateFormat: 'dddd, d. MMMM yyyy',
    use12HourTime: false,
};
export function configureDisplaySettings(value: Partial<DisplaySettings>) {
    displaySettings = { ...displaySettings, ...value };
}
const labels: Record<string, string> = {
    Missing: 'Missing',
    Downloading: 'Downloading',
    Available: 'Available',
    Unverified: 'Unverified',
    VerifiedGoodDump: 'Verified good dump [!]',
    Modified: 'Modified',
    Base: 'Base game',
    Update: 'Update',
    Dlc: 'DLC',
    Rom: 'ROM',
    Descriptor: 'Descriptor',
    Track: 'Track',
    Playlist: 'Playlist',
    Directory: 'Directory',
    Support: 'Support file',
    Queued: 'Queued',
    Paused: 'Paused',
    Started: 'Started',
    ClientDefault: 'Client default',
    Completed: 'Completed',
    Importing: 'Importing',
    Imported: 'Imported',
    Failed: 'Failed',
    Grabbed: 'Grabbed',
    Upgraded: 'Upgraded',
    DownloadFailed: 'Download failed',
    ImportFailed: 'Import failed',
    Deleted: 'Deleted',
    Renamed: 'Renamed',
    Verified: 'Verified',
    ScanMatched: 'Matched during scan',
    Cooldown: 'Cooldown',
    Permanent: 'Permanent',
    Warning: 'Warning',
    Error: 'Error',
    Running: 'Running',
    Succeeded: 'Succeeded',
    Interrupted: 'Interrupted',
    RssSync: 'RSS sync',
    ProwlarrSync: 'Prowlarr sync',
    DownloadRefresh: 'Download refresh',
    LibraryScan: 'Library scan',
    HealthCheck: 'Health check',
    Backup: 'Backup',
    RecyclingCleanup: 'Recycling cleanup',
    Igdb: 'IGDB',
    ScreenScraper: 'ScreenScraper.fr',
    Discord: 'Discord webhook',
    Gotify: 'Gotify',
    Telegram: 'Telegram bot',
    Generic: 'Generic HTTP webhook',
    Forms: 'Forms (Ludus sign-in page)',
    Basic: 'Basic (browser dialog)',
    Light: 'Light',
    Dark: 'Dark',
    Auto: 'Auto',
    QBittorrent: 'qBittorrent',
    Sabnzbd: 'SABnzbd',
    All: 'All rules',
    Any: 'Any rule',
    Equals: 'Equals',
    Contains: 'Contains',
    Regex: 'Regular expression',
    GreaterThanOrEqual: 'Greater than or equal',
    Region: 'Region',
    Language: 'Language',
    Extension: 'Extension',
    ReleaseTitle: 'Release title',
    Revision: 'Revision',
    Status: 'Status',
    ContentKind: 'Content kind',
    Serial: 'Serial',
    TitleId: 'Title ID',
};
export function label(value: string) {
    return Object.hasOwn(labels, value) ? labels[value] : value;
}
export function bytes(value: number | null | undefined) {
    if (value == null || !Number.isFinite(value)) return '—';
    const unit = Math.min(4, Math.max(0, Math.floor(Math.log(Math.max(1, value)) / Math.log(1024))));
    return `${new Intl.NumberFormat('en', { maximumFractionDigits: unit ? 1 : 0 }).format(value / 1024 ** unit)} ${['B', 'KiB', 'MiB', 'GiB', 'TiB'][unit]}`;
}
export function dateOnly(
    value: unknown,
    style: 'short' | 'long' = 'long',
    settings: DisplaySettings = displaySettings,
) {
    if (!value) return '—';
    const parsed = new Date(String(value));
    if (Number.isNaN(parsed.valueOf())) return '—';
    const day = parsed.getDate();
    const year = String(parsed.getFullYear()).padStart(4, '0');
    if (style === 'short') {
        const dd = String(day).padStart(2, '0');
        const mm = String(parsed.getMonth() + 1).padStart(2, '0');
        switch (settings.shortDateFormat) {
            case 'yyyy-MM-dd':
                return `${year}-${mm}-${dd}`;
            case 'MM/dd/yyyy':
                return `${mm}/${dd}/${year}`;
            default:
                return `${dd}.${mm}.${year}`;
        }
    }
    const month = new Intl.DateTimeFormat('en', { month: 'long' }).format(parsed);
    if (settings.longDateFormat === 'MMMM d, yyyy') return `${month} ${day}, ${year}`;
    const formatted = `${day}. ${month} ${year}`;
    if (settings.longDateFormat === 'dddd, d. MMMM yyyy') {
        const weekday = new Intl.DateTimeFormat('en', { weekday: 'long' }).format(parsed);
        return `${weekday}, ${formatted}`;
    }
    return formatted;
}
export function timeOnly(value: unknown, settings: DisplaySettings = displaySettings) {
    if (!value) return '—';
    const parsed = new Date(String(value));
    if (Number.isNaN(parsed.valueOf())) return '—';
    return new Intl.DateTimeFormat('en', {
        hour: 'numeric',
        minute: '2-digit',
        hour12: settings.use12HourTime,
    }).format(parsed);
}
export function date(value: unknown, style: 'short' | 'long' = 'long') {
    const formatted = dateOnly(value, style);
    return style === 'long' && formatted !== '—' ? `${formatted} · ${timeOnly(value)}` : formatted;
}
