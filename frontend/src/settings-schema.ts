import type { FormField } from './forms';
export const field = (key: string, label: string, extra: Partial<FormField> = {}): FormField => ({
  key,
  label,
  ...extra,
});
const text = (key: string, label: string, maxLength = 128) =>
  field(key, label, { required: true, maxLength });
const toggle = (key: string, label: string) => field(key, label, { type: 'boolean' });
const number = (key: string, label: string, min: number, max: number) =>
  field(key, label, { type: 'number', required: true, min, max });
const secret = (key: string, label: string) => field(key, label, { type: 'secret' });
const select = (key: string, label: string, options: string[]) =>
  field(key, label, { type: 'select', options, required: true });
const list = (key: string, label: string, numeric = false) =>
  field(key, label, {
    type: numeric ? 'numbers' : 'list',
    hint: 'Separate with commas',
    ...(numeric ? { pattern: '[0-9,\\s]*' } : {}),
  });
export const rootFields = [
  { ...text('name', 'Name'), placeholder: 'ROMs' },
  { ...text('path', 'Absolute directory path', 4096), placeholder: '/roms' },
];
export const platformFields = [
  text('name', 'Name'),
  field('slug', 'Slug', { required: true, pattern: '[a-z0-9-]{1,64}', maxLength: 64 }),
  field('accentColor', 'Accent color', { type: 'color' }),
  toggle('monitored', 'Monitor platform'),
  toggle('supportsFolderGames', 'Folder-based games'),
  toggle('extractArchives', 'Extract archives'),
  select('primaryMetadataProvider', 'Primary provider', ['Igdb', 'ScreenScraper']),
  toggle('metadataFallbackEnabled', 'Allow provider fallback'),
  field('igdbPlatformId', 'IGDB platform ID', {
    type: 'nullableNumber',
    min: 1,
    max: 2147483647,
  }),
  field('screenScraperSystemId', 'ScreenScraper system ID', {
    type: 'nullableNumber',
    min: 1,
    max: 2147483647,
  }),
  { ...list('allowedExtensions', 'File extensions'), required: true },
  list('torznabCategories', 'Torznab categories', true),
];
export const platformDefaults = {
  name: '',
  slug: '',
  accentColor: '#ae9573',
  monitored: true,
  supportsFolderGames: false,
  extractArchives: true,
  primaryMetadataProvider: 'Igdb',
  metadataFallbackEnabled: true,
  igdbPlatformId: null,
  screenScraperSystemId: null,
  allowedExtensions: [],
  torznabCategories: [1000],
};
export const indexerFields = [
  text('name', 'Name'),
  field('baseUrl', 'Base URL without API key', {
    type: 'url',
    required: true,
    maxLength: 2048,
  }),
  secret('apiKey', 'API key'),
  select('kind', 'Type', ['Torznab', 'Newznab']),
  select('protocol', 'Protocol', ['Torrent', 'Usenet']),
  toggle('enableRss', 'Enable RSS'),
  toggle('enableAutomaticSearch', 'Automatic search'),
  toggle('enableInteractiveSearch', 'Interactive search'),
  number('priority', 'Priority', 1, 100),
  number('minimumSeeders', 'Minimum seeders', 0, 1000000),
  list('categories', 'Categories', true),
];
export const indexerDefaults = {
  name: '',
  baseUrl: '',
  kind: 'Torznab',
  protocol: 'Torrent',
  enableRss: true,
  enableAutomaticSearch: true,
  enableInteractiveSearch: true,
  priority: 25,
  minimumSeeders: 1,
  categories: [1000],
};
const clientName = text('name', 'Name');
const clientEnabled = toggle('enabled', 'Enabled');
const clientUsername = secret('username', 'Username');
const clientPassword = secret('password', 'Password');
const clientApiKey = secret('apiKey', 'API Key');
const clientHandlingFields = [
  number('priority', 'Client priority', 1, 100),
  field('postImportTag', 'Post-import tag', { maxLength: 64, pattern: '[a-zA-Z0-9_-]*' }),
  toggle('removeCompleted', 'Remove completed jobs'),
  toggle('removeFailed', 'Remove failed jobs'),
];
export const clientKinds = ['QBittorrent', 'Transmission', 'Sabnzbd'];
export const clientFields = [
  clientName,
  select('kind', 'Client', clientKinds),
  field('baseUrl', 'Base URL', { type: 'url', required: true, maxLength: 2048 }),
  clientUsername,
  clientPassword,
  clientApiKey,
  clientEnabled,
  ...clientHandlingFields,
];
export const qBittorrentFields = [
  clientName,
  { ...clientEnabled, label: 'Enable' } satisfies FormField,
  text('host', 'Host', 253),
  number('port', 'Port', 1, 65535),
  field('useSsl', 'Use SSL', {
    type: 'boolean',
    hint: 'Connect to the Web UI over HTTPS.',
  }),
  field('urlBase', 'URL base', {
    maxLength: 2048,
    hint: 'Optional reverse proxy path, e.g. /qbittorrent.',
  }),
  {
    ...clientApiKey,
    hint: 'Optional since qBittorrent 5.2.0. The key takes precedence over username and password.',
  } satisfies FormField,
  clientUsername,
  clientPassword,
  field('category', 'Category', {
    readOnly: true,
    hint: 'Ludus tracks downloads in this category.',
  }),
  select('initialState', 'Initial state', ['ClientDefault', 'Started', 'Paused']),
  field('qBittorrentSequentialOrder', 'Sequential order', {
    type: 'boolean',
    hint: 'Download torrent pieces in order.',
  }),
  field('qBittorrentFirstAndLastFirst', 'First and last first', {
    type: 'boolean',
    hint: 'Prioritize the first and last torrent pieces.',
  }),
  ...clientHandlingFields,
];
export const clientDefaults = {
  name: '',
  kind: 'QBittorrent',
  baseUrl: '',
  enabled: true,
  priority: 25,
  postImportTag: 'ludus-imported',
  removeCompleted: false,
  removeFailed: true,
};
export const mappingFields = [
  text('host', 'Client host (without port)', 253),
  text('remotePath', 'Remote path', 4096),
  text('localPath', 'Local path', 4096),
];
export const providerFields = [
  toggle('enabled', 'Enabled'),
  secret('clientId', 'Client ID / developer ID'),
  secret('clientSecret', 'Client secret / developer password'),
  secret('username', 'ScreenScraper username'),
  secret('password', 'ScreenScraper password'),
  number('cacheDurationHours', 'Cache duration (hours)', 1, 8760),
];
export const webhookFields = [
  text('name', 'Name'),
  select('kind', 'Connection type', ['Discord', 'Gotify', 'Telegram', 'Generic']),
  secret('url', 'Webhook URL'),
  secret('authorization', 'Authorization header (optional)'),
  secret('token', 'Token (Gotify/Telegram)'),
  field('target', 'Target / Telegram chat ID', { maxLength: 512 }),
  toggle('enabled', 'Enabled'),
];
export const profileFields = [
  text('name', 'Name'),
  number('minimumScore', 'Minimum score', -2147483648, 2147483647),
  toggle('allowUpgrades', 'Allow upgrades'),
  number('upgradeUntilScore', 'Upgrade until score (cutoff)', -2147483648, 2147483647),
  list('allowedRegions', 'Allowed regions (empty = all)'),
  list('excludedRegions', 'Excluded regions'),
  toggle('rejectBeta', 'Reject beta'),
  toggle('rejectDemo', 'Reject demo'),
  toggle('rejectPrototype', 'Reject prototype'),
  toggle('allowUpdates', 'Allow updates'),
  toggle('allowDlc', 'Allow DLC'),
];
export const formatFields = [text('name', 'Name'), select('matchMode', 'Combine rules', ['All', 'Any'])];
const bytesPerMiB = 1024 ** 2;
export const mediaSections = [
  {
    title: 'Game Naming',
    fields: [
      {
        ...toggle('renameFiles', 'Rename game files'),
        hint: 'When off, Ludus keeps the original file name.',
      },
      {
        ...toggle('useCanonicalDatNames', 'Use canonical DAT names'),
        hint: 'When renaming is enabled, use the canonical name for a single file with an unambiguous DAT match.',
      },
      {
        ...text('namingSchema', 'Game folder and file format', 512),
        placeholder: '{Game Title} ({Year})/{Game Title} ({Region}).{ext}',
        hint: 'Example format output: Super Mario World (1990)/Super Mario World (USA).sfc. Separate folders with / and use {Game Title}, {Year}, {Region}, and {ext}.',
      },
    ],
  },
  {
    title: 'Folders',
    fields: [
      {
        ...toggle('createEmptyFolders', 'Create empty game folders'),
        hint: 'Create missing folders for monitored games during a library scan.',
      },
      {
        ...toggle('deleteEmptyFolders', 'Delete empty game folders'),
        hint: 'During a scan, remove empty folders managed by Ludus if the game is unmonitored or empty folder creation is off.',
      },
    ],
  },
  {
    title: 'Importing',
    fields: [
      {
        ...toggle('skipFreeSpaceCheck', 'Skip free space check'),
        hint: 'Use this when Ludus cannot detect the free space on the destination volume.',
      },
      {
        ...number(
          'minimumFreeSpaceBytes',
          'Minimum free space (MiB)',
          0,
          Number.MAX_SAFE_INTEGER / bytesPerMiB,
        ),
        bytesPerUnit: bytesPerMiB,
        placeholder: '100',
        hint: 'Keep at least this much space free after an import. Set to 0 to allow the destination to fill.',
      },
      {
        ...toggle('preferHardlinks', 'Use hardlinks instead of copying'),
        hint: 'Hardlinks use no extra space for file contents. Ludus copies the file when it cannot link it.',
      },
      {
        ...number('maximumArchiveEntries', 'Maximum archive entries', 1, 1000000),
        placeholder: '100000',
        hint: 'Limits the number of entries processed when importing ZIP and 7z downloads.',
      },
      {
        ...number('maximumExtractedBytes', 'Maximum extracted bytes', 1, 17592186044416),
        placeholder: '536870912000',
        hint: 'Limits the combined size of extracted files for a download. Example: 536870912000 bytes (500 GiB).',
      },
    ],
  },
  {
    title: 'File Management',
    fields: [
      {
        ...text('recyclingBinPath', 'Recycling bin', 4096),
        placeholder: '/config/RecyclingBin',
        hint: 'Ludus stores replaced game files here. Use an absolute path outside all root folders.',
      },
      {
        ...number('recyclingRetentionDays', 'Recycling bin cleanup (days)', 1, 3650),
        placeholder: '7',
        hint: 'Ludus cleans up recycled files from completed imports after this many days.',
      },
    ],
  },
  {
    title: 'Permissions',
    fields: [
      field('directoryPermissions', 'Folder permissions (octal)', {
        required: true,
        pattern: '0[0-7]{3}',
        maxLength: 4,
        placeholder: '0755',
        hint: 'Linux example: 0755 (drwxr-xr-x). Applied to newly created folders.',
      }),
      field('filePermissions', 'File permissions (octal)', {
        required: true,
        pattern: '0[0-7]{3}',
        maxLength: 4,
        placeholder: '0644',
        hint: 'Linux example: 0644 (-rw-r--r--). Hardlinked files keep the source permissions.',
      }),
      field('mediaGroup', 'Media group', {
        maxLength: 128,
        placeholder: 'media',
        hint: 'Optional Linux group name for new folders and copied files.',
      }),
    ],
  },
];
export const mediaFields = mediaSections.flatMap(({ fields }) => fields);
export const hostFields = [
  { ...text('instanceName', 'Instance name'), hint: 'Name shown in the browser tab.' },
];
export const taskIntervalFields = [
  number('downloadRefreshIntervalSeconds', 'Download refresh interval (seconds)', 5, 3600),
  number('libraryScanIntervalHours', 'Library scan interval (hours)', 1, 8760),
  number('healthCheckIntervalMinutes', 'Health check interval (minutes)', 1, 1440),
];
export const backupFields = [
  {
    ...number('backupIntervalHours', 'Interval (hours)', 1, 8760),
    hint: 'Time between automatic backups.',
  },
  {
    ...number('backupRetentionCount', 'Retention (backups)', 1, 1000),
    hint: 'Number of automatic backups to keep.',
  },
];
export const mediaLinkFields = [
  {
    ...number('mediaLinkLifetimeSeconds', 'Media link lifetime (seconds)', 30, 3600),
    hint: 'How long a signed download link remains valid.',
  },
];
export const generalFields = [...hostFields, ...taskIntervalFields, ...backupFields, ...mediaLinkFields];
export const metadataLanguageFields = [
  select('metadataLanguage', 'Preferred metadata language', ['de', 'en', 'fr', 'es', 'it', 'pt']),
];
export const indexerPolicyFields = [
  field('minimumAgeMinutes', 'Minimum age (minutes)', {
    type: 'number',
    required: true,
    min: 0,
    max: 10080,
    hint: '0 disables the rule. It applies to Usenet with a known publish time; missing timestamps are not rejected.',
  }),
  field('maximumIndexerSizeBytes', 'Maximum size (bytes)', {
    type: 'number',
    required: true,
    min: 0,
    max: Number.MAX_SAFE_INTEGER,
    hint: '0 means unlimited.',
  }),
  number('rssIntervalMinutes', 'RSS sync interval (minutes)', 1, 1440),
];
export const downloadHandlingFields = [
  toggle('enableCompletedDownloadHandling', 'Enable completed download handling'),
  toggle('redownloadFailed', 'Redownload failed automatic grabs'),
  toggle('redownloadFailedFromInteractiveSearch', 'Redownload failed interactive grabs'),
];
export const dateDisplayFields = [
  select('shortDateFormat', 'Short date format', ['dd.MM.yyyy', 'yyyy-MM-dd', 'MM/dd/yyyy']),
  select('longDateFormat', 'Long date format', ['dddd, d. MMMM yyyy', 'd. MMMM yyyy', 'MMMM d, yyyy']),
  toggle('use12HourTime', '12-hour time format'),
];
export const loginFields = [
  {
    ...select('authenticationMethod', 'Authentication method', ['Forms', 'Basic']),
    hint: 'Choose the sign-in page or the browser’s HTTP Basic prompt. Basic requires HTTPS.',
  },
  field('username', 'Username', { required: true, maxLength: 128, placeholder: 'admin' }),
];
export const proxyFields = [
  {
    ...toggle('trustForwardedHeaders', 'Trust proxy headers'),
    hint: 'Accept forwarded address and protocol headers from the trusted networks below.',
  },
  number('forwardLimit', 'Maximum proxy hops', 1, 10),
  {
    ...list('trustedProxyNetworks', 'Trusted networks'),
    placeholder: '192.168.1.10/32, 127.0.0.1/32',
    hint: 'Enter the private or loopback CIDRs of your reverse proxies, separated by commas. Use /32 for a single IPv4 address.',
  },
];
export const securityFields = [...loginFields, ...proxyFields];
