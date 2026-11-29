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
export const rootFields = [text('name', 'Name'), text('path', 'Absolute directory path', 4096)];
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
export const mediaFields = [
  text('namingSchema', 'Naming schema', 512),
  toggle('useCanonicalDatNames', 'Use canonical DAT names'),
  toggle('preferHardlinks', 'Prefer hardlinks'),
  toggle('renameFiles', 'Rename files'),
  toggle('createEmptyFolders', 'Create empty game folders'),
  toggle('deleteEmptyFolders', 'Delete empty managed game folders'),
  toggle('skipFreeSpaceCheck', 'Skip free space check'),
  field('minimumFreeSpaceBytes', 'Minimum free space (bytes)', {
    type: 'number',
    required: true,
    min: 0,
    max: Number.MAX_SAFE_INTEGER,
    hint: '0 allows the target to be filled completely; hardlinks need no additional file-content space.',
  }),
  field('filePermissions', 'File permissions (octal)', {
    required: true,
    pattern: '0[0-7]{3}',
    maxLength: 4,
  }),
  field('directoryPermissions', 'Directory permissions (octal)', {
    required: true,
    pattern: '0[0-7]{3}',
    maxLength: 4,
  }),
  field('mediaGroup', 'Optional media group', { maxLength: 128 }),
  text('recyclingBinPath', 'Recycling bin path', 4096),
  number('recyclingRetentionDays', 'Recycling retention (days)', 1, 3650),
  number('maximumArchiveEntries', 'Maximum archive entries', 1, 1000000),
  number('maximumExtractedBytes', 'Maximum extracted bytes', 1, 17592186044416),
];
export const generalFields = [
  text('instanceName', 'Instance name'),
  number('downloadRefreshIntervalSeconds', 'Download interval (seconds)', 5, 3600),
  number('libraryScanIntervalHours', 'Scan interval (hours)', 1, 8760),
  number('healthCheckIntervalMinutes', 'Health check (minutes)', 1, 1440),
  number('backupIntervalHours', 'Backup interval (hours)', 1, 8760),
  number('backupRetentionCount', 'Backup retention count', 1, 1000),
  number('mediaLinkLifetimeSeconds', 'Media link lifetime (seconds)', 30, 3600),
];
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
export const appearanceFields = [select('theme', 'Appearance', ['Light', 'Dark', 'Auto'])];
export const securityFields = [
  select('authenticationMethod', 'Authentication method', ['Forms', 'Basic']),
  field('username', 'Username', { required: true, maxLength: 128 }),
  toggle('trustForwardedHeaders', 'Trust proxy headers'),
  number('forwardLimit', 'Maximum proxy hops', 1, 10),
  list('trustedProxyNetworks', 'Trusted private CIDR networks'),
];
