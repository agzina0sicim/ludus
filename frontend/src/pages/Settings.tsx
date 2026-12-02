import { Fragment, useId, useState, type ReactNode } from 'react';
import { Link, Navigate, Route, Routes } from 'react-router-dom';
import { Plus, Pencil, Trash2, Save } from 'lucide-react';
import { api, resetCsrf } from '../api';
import { useResource } from '../hooks';
import { date, dateOnly, timeOnly, label } from '../display';
import { CrudSection, Editor, Fields, payload, type FormField, type Values } from '../forms';
import { SettingsLayout, SettingsActions } from '../SettingsToolbar';
import * as schema from '../settings-schema';
import { settingsSections } from '../settings-sections';
import { DownloadClientEditor } from './DownloadClientEditor';
import { ProwlarrSettings } from './ProwlarrSettings';
import { Action, Badge, Button, Confirm, Empty, ErrorBox, Field, Loading, Modal, useToast } from '../ui';
import type { Platform, Profile, Row } from '../types';

export default function SettingsPage() {
    return (
        <section className="admin-page compact-page">
            <SettingsLayout title="Settings">
                <Routes>
                    <Route index element={<SettingsDirectory />} />
                    <Route path="media" element={<MediaSettings />} />
                    <Route path="dat" element={<DatSettings />} />
                    <Route path="profiles" element={<ProfileSettings view="profiles" />} />
                    <Route path="formats" element={<ProfileSettings view="formats" />} />
                    <Route path="indexers" element={<Indexers />} />
                    <Route path="clients" element={<Clients />} />
                    <Route path="metadata" element={<MetadataSettings />} />
                    <Route path="connect" element={<ConnectSettings />} />
                    <Route path="ui" element={<UiSettings />} />
                    <Route path="general" element={<GeneralSettings />} />
                    <Route path="*" element={<Navigate replace to="/settings/media" />} />
                </Routes>
            </SettingsLayout>
        </section>
    );
}
function SettingsDirectory() {
    return (
        <div className="settings-directory">
            {settingsSections.map(([slug, name, description]) => (
                <Link key={slug} to={slug}>
                    <h2>{name}</h2>
                    <p>{description}</p>
                </Link>
            ))}
        </div>
    );
}
function MediaSettings() {
    const [monitor, setMonitor] = useState<Row>();
    return (
        <>
            <SettingsForm sections={schema.mediaSections} compact />
            <CrudSection
                title="Root Folders"
                endpoint="root-folders"
                fields={schema.rootFields}
                defaults={{ name: '', path: '' }}
                columns={[
                    { key: 'name', label: 'Name' },
                    { key: 'path', label: 'Path' },
                ]}
            />
            <CrudSection
                title="Platforms"
                endpoint="platforms"
                fields={schema.platformFields}
                defaults={schema.platformDefaults}
                columns={[
                    { key: 'name', label: 'Name' },
                    { key: 'allowedExtensions', label: 'Extensions' },
                    { key: 'monitored', label: 'Monitoring' },
                ]}
                extra={(row) => (
                    <Button onClick={() => setMonitor(row)}>
                        {row.monitored ? 'Unmonitor all' : 'Monitor all'}
                    </Button>
                )}
            />
            {monitor && (
                <Confirm
                    title="Change platform monitoring?"
                    text="Changes monitoring for the platform and all its games."
                    onClose={() => setMonitor(undefined)}
                    onConfirm={() =>
                        api(`platforms/${monitor.id}/monitoring`, {
                            method: 'PUT',
                            body: { monitored: !monitor.monitored },
                        })
                    }
                />
            )}
        </>
    );
}
type SettingsFormSection =
    | {
          title: string;
          fields: FormField[];
          beforeFields?: ReactNode;
          preview?: (values: Values) => ReactNode;
      }
    | { title: string; content: ReactNode };

function SettingsForm({ sections, compact = false }: { sections: SettingsFormSection[]; compact?: boolean }) {
    const formId = useId();
    const data = useResource<Row>('settings');
    const toast = useToast();
    const [changes, setChanges] = useState<Values>({});
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState<unknown>();
    const dirty = Object.keys(changes).length > 0;
    const values = { ...data.data, ...changes };
    const editableFields = sections.flatMap((section) => ('fields' in section ? section.fields : []));
    return (
        <>
            <SettingsActions>
                <Button type="submit" form={formId} disabled={busy || !dirty} busy={busy}>
                    <Save size={20} />
                    {dirty ? 'Save' : 'No changes'}
                </Button>
            </SettingsActions>
            <ErrorBox error={error || data.error} retry={data.reload} />
            <form
                id={formId}
                onSubmit={async (event) => {
                    event.preventDefault();
                    if (busy || !dirty) return;
                    setBusy(true);
                    setError(undefined);
                    try {
                        const current = await api<Row>('settings');
                        const merged = { ...current, ...changes };
                        await api('settings', {
                            method: 'PUT',
                            body: payload(
                                [
                                    ...schema.mediaFields,
                                    ...schema.generalFields,
                                    ...schema.metadataLanguageFields,
                                    ...schema.indexerPolicyFields,
                                    ...schema.downloadHandlingFields,
                                    ...schema.dateDisplayFields,
                                ],
                                merged,
                            ),
                        });
                        setChanges({});
                        toast('Settings saved.');
                    } catch (err) {
                        setError(err);
                    } finally {
                        setBusy(false);
                    }
                }}
            />
            {sections.map((section) => {
                if ('content' in section) return <Fragment key={section.title}>{section.content}</Fragment>;
                return (
                    <section className="settings-section" key={section.title}>
                        <h2>{section.title}</h2>
                        {data.data && (
                            <fieldset className="settings-form" disabled={busy}>
                                {section.beforeFields}
                                <Fields
                                    form={formId}
                                    compact={compact}
                                    fields={section.fields}
                                    values={values}
                                    onChange={(next) => {
                                        setChanges(
                                            Object.fromEntries(
                                                editableFields
                                                    .filter(({ key }) => next[key] !== data.data?.[key])
                                                    .map(({ key }) => [key, next[key]]),
                                            ),
                                        );
                                    }}
                                />
                                {section.preview?.(values)}
                            </fieldset>
                        )}
                    </section>
                );
            })}
            {!data.data && data.loading && <Loading />}
        </>
    );
}
function Indexers() {
    return (
        <>
            <CrudSection
                title="Indexers"
                cards
                endpoint="indexers"
                fields={schema.indexerFields}
                defaults={schema.indexerDefaults}
                columns={[
                    { key: 'name', label: 'Name' },
                    { key: 'kind', label: 'Type' },
                    { key: 'baseUrl', label: 'URL' },
                    { key: 'enableRss', label: 'RSS' },
                ]}
                testEndpoint={(row) => `indexers/${row.id}/test`}
                canEdit={(row) => row.prowlarrIndexerId == null}
            />
            <ProwlarrSettings />
            <SettingsForm sections={[{ title: 'Selection & RSS', fields: schema.indexerPolicyFields }]} />
        </>
    );
}
function Clients() {
    return (
        <>
            <CrudSection
                title="Download clients"
                cards
                endpoint="download-clients"
                fields={schema.clientFields}
                defaults={schema.clientDefaults}
                columns={[
                    { key: 'name', label: 'Name' },
                    { key: 'kind', label: 'Client' },
                    { key: 'baseUrl', label: 'URL' },
                    { key: 'enabled', label: 'Status' },
                ]}
                testEndpoint={(row) => `download-clients/${row.id}/test`}
                renderEditor={(props) => <DownloadClientEditor {...props} />}
            />
            <SettingsForm
                sections={[{ title: 'Completed Download Handling', fields: schema.downloadHandlingFields }]}
            />
            <CrudSection
                title="Remote Path Mappings"
                endpoint="remote-path-mappings"
                fields={schema.mappingFields}
                defaults={{ host: '', remotePath: '', localPath: '' }}
                columns={[
                    { key: 'host', label: 'Host' },
                    { key: 'remotePath', label: 'Remote path' },
                    { key: 'localPath', label: 'Local path' },
                ]}
            />
        </>
    );
}
function MetadataSettings() {
    const [systems, setSystems] = useState<{ provider: string; items: { id: number; name: string }[] }>();
    return (
        <>
            <SettingsForm
                sections={[
                    {
                        title: 'Metadata language',
                        fields: schema.metadataLanguageFields,
                    },
                ]}
            />
            <CrudSection
                title="Metadata providers"
                cards
                endpoint="metadata/providers"
                fields={schema.providerFields}
                defaults={{}}
                allowCreate={false}
                idKey="provider"
                columns={[
                    { key: 'provider', label: 'Provider' },
                    { key: 'enabled', label: 'Status' },
                    { key: 'cacheDurationHours', label: 'Cache (hours)' },
                ]}
                testEndpoint={(row) => `metadata/${row.provider}/test`}
                extra={(row) => (
                    <Action
                        run={async () => {
                            const items = await api<{ id: number; name: string }[]>(
                                `metadata/${row.provider}/systems`,
                            );
                            setSystems({ provider: String(row.provider), items });
                        }}
                    >
                        System IDs
                    </Action>
                )}
            />
            <div className="panel">
                <h2>Priority per platform</h2>
                <p className="muted">
                    Configure the primary provider, fallback, and system IDs on each platform.
                </p>
                <Link className="button" to="/settings/media">
                    Manage platforms
                </Link>
            </div>
            {systems && (
                <Modal title={`${systems.provider} · ${'System IDs'}`} onClose={() => setSystems(undefined)}>
                    <div className="table-wrap">
                        <table>
                            <thead>
                                <tr>
                                    <th>ID</th>
                                    <th>Name</th>
                                </tr>
                            </thead>
                            <tbody>
                                {systems.items.map((item) => (
                                    <tr key={item.id}>
                                        <td>{item.id}</td>
                                        <td>{item.name}</td>
                                    </tr>
                                ))}
                            </tbody>
                        </table>
                    </div>
                </Modal>
            )}
        </>
    );
}
function DatSettings() {
    const toast = useToast();
    const data = useResource<Row[]>('dat-files');
    const platforms = useResource<Platform[]>('platforms');
    const [platform, setPlatform] = useState('');
    const [file, setFile] = useState<File>();
    const [inputKey, setInputKey] = useState(0);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState<unknown>();
    const [remove, setRemove] = useState<Row>();
    return (
        <section className="settings-section">
            <h2>DAT files</h2>
            <form
                className="panel upload-form"
                onSubmit={async (event) => {
                    event.preventDefault();
                    if (!file) return;
                    setBusy(true);
                    setError(undefined);
                    try {
                        const body = new FormData();
                        body.append('platformId', platform);
                        body.append('file', file);
                        const result = await api<{ games: number; roms: number; alreadyImported: boolean }>(
                            'dat-files',
                            { method: 'POST', body },
                        );
                        toast(
                            result.alreadyImported
                                ? 'This DAT file was already imported.'
                                : `${result.games} ${'games'} · ${result.roms} ROMs`,
                        );
                        setFile(undefined);
                        setInputKey((value) => value + 1);
                    } catch (err) {
                        setError(err);
                    } finally {
                        setBusy(false);
                    }
                }}
            >
                <Field label="Platform">
                    <select required value={platform} onChange={(event) => setPlatform(event.target.value)}>
                        <option value="">Select</option>
                        {platforms.data?.map((item) => (
                            <option key={item.id} value={item.id}>
                                {item.name}
                            </option>
                        ))}
                    </select>
                </Field>
                <Field label="DAT file">
                    <input
                        key={inputKey}
                        type="file"
                        accept=".dat"
                        required
                        onChange={(event) => {
                            const selected = event.target.files?.[0];
                            if (selected && selected.size > 268435456) {
                                event.target.setCustomValidity('Maximum 256 MiB.');
                                setFile(undefined);
                            } else {
                                event.target.setCustomValidity('');
                                setFile(selected);
                            }
                        }}
                    />
                </Field>
                <Button variant="primary" type="submit" busy={busy}>
                    Import
                </Button>
            </form>
            <ErrorBox error={error || data.error || platforms.error} retry={data.reload} />
            {!data.data && data.loading ? (
                <Loading />
            ) : data.data?.length === 0 ? (
                <Empty title="No DAT files yet" />
            ) : (
                <div className="table-wrap">
                    <table>
                        <thead>
                            <tr>
                                <th>Name</th>
                                <th>Platform</th>
                                <th>ROMs</th>
                                <th>Imported</th>
                                <th>Status</th>
                                <th>Actions</th>
                            </tr>
                        </thead>
                        <tbody>
                            {data.data?.map((item) => (
                                <tr key={item.id}>
                                    <td className="title-cell">
                                        {String(item.name)}
                                        <small>{String(item.datVersion ?? '')}</small>
                                    </td>
                                    <td>{platforms.data?.find((p) => p.id === item.platformId)?.name}</td>
                                    <td>{String(item.roms)}</td>
                                    <td>{date(item.importedAtUtc)}</td>
                                    <td>
                                        <Badge tone={item.enabled ? 'good' : ''}>
                                            {item.enabled ? 'Enabled' : 'Disabled'}
                                        </Badge>
                                    </td>
                                    <td>
                                        <div className="actions">
                                            <Action
                                                run={() =>
                                                    api(`dat-files/${item.id}`, {
                                                        method: 'PUT',
                                                        body: { enabled: !item.enabled },
                                                    })
                                                }
                                            >
                                                {item.enabled ? 'Disable' : 'Enable'}
                                            </Action>
                                            <Button
                                                className="icon-button"
                                                aria-label="Remove DAT"
                                                onClick={() => setRemove(item)}
                                            >
                                                <Trash2 size={17} />
                                            </Button>
                                        </div>
                                    </td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {remove && (
                <Confirm
                    title="Remove DAT file?"
                    text="Removes checksums from the database. ROM files are retained."
                    onClose={() => setRemove(undefined)}
                    onConfirm={() => api(`dat-files/${remove.id}`, { method: 'DELETE' })}
                />
            )}
        </section>
    );
}
type FormatScore = { customFormatId: number; score: number };
type FormatRule = { field: string; operator: string; value: string; negate: boolean; required: boolean };
function ProfileSettings({ view }: { view: 'profiles' | 'formats' }) {
    const profiles = useResource<Profile[]>('profiles');
    const formats = useResource<Row[]>('custom-formats');
    const platforms = useResource<Platform[]>('platforms');
    const [editProfile, setEditProfile] = useState<Values>();
    const [editFormat, setEditFormat] = useState<Values>();
    const [remove, setRemove] = useState<{ path: string; name: string }>();
    const defaultRule: FormatRule = {
        field: 'Region',
        operator: 'Equals',
        value: '',
        negate: false,
        required: false,
    };
    return (
        <div className={`profile-settings-view ${view}`}>
            <section className="settings-section profiles-section">
                <div className="section-heading">
                    <div>
                        <h2>Quality profiles</h2>
                    </div>
                    <Button
                        onClick={() =>
                            setEditProfile({
                                name: '',
                                platformId: platforms.data?.[0]?.id ?? '',
                                minimumScore: 0,
                                allowUpgrades: true,
                                upgradeUntilScore: 100,
                                allowedRegions: [],
                                excludedRegions: [],
                                rejectBeta: true,
                                rejectDemo: true,
                                rejectPrototype: true,
                                allowUpdates: true,
                                allowDlc: true,
                                formats: [],
                            })
                        }
                    >
                        <Plus size={17} />
                        Add profile
                    </Button>
                </div>
                <ErrorBox error={profiles.error || formats.error} retry={profiles.reload} />
                {profiles.loading && !profiles.data && <Loading />}
                <div className="profile-grid">
                    {profiles.data?.map(({ profile, formats: scores }) => (
                        <article className="panel" key={profile.id}>
                            <div className="section-heading">
                                <h3>{profile.name}</h3>
                                <div className="actions">
                                    <Button
                                        className="icon-button"
                                        aria-label={`${'Edit'}: ${profile.name}`}
                                        onClick={() => setEditProfile({ ...profile, formats: scores })}
                                    >
                                        <Pencil size={17} />
                                    </Button>
                                    <Button
                                        className="icon-button"
                                        aria-label={`${'Remove'}: ${profile.name}`}
                                        onClick={() =>
                                            setRemove({ path: `profiles/${profile.id}`, name: profile.name })
                                        }
                                    >
                                        <Trash2 size={17} />
                                    </Button>
                                </div>
                            </div>
                            <dl className="facts">
                                <div>
                                    <dt>Platform</dt>
                                    <dd>
                                        {platforms.data?.find((x) => x.id === profile.platformId)?.name ??
                                            `#${profile.platformId}`}
                                    </dd>
                                </div>
                                <div>
                                    <dt>Minimum</dt>
                                    <dd>{profile.minimumScore}</dd>
                                </div>
                                <div>
                                    <dt>Cutoff</dt>
                                    <dd>{profile.upgradeUntilScore}</dd>
                                </div>
                            </dl>
                            <Badge tone={profile.allowUpgrades ? 'good' : ''}>
                                {profile.allowUpgrades ? 'Upgrades enabled' : 'Upgrades disabled'}
                            </Badge>
                            <ul className="score-list">
                                {scores.map((score) => (
                                    <li key={score.customFormatId}>
                                        <span>
                                            {String(
                                                formats.data?.find((item) => item.id === score.customFormatId)
                                                    ?.name ?? `#${score.customFormatId}`,
                                            )}
                                        </span>
                                        <strong>
                                            {score.score > 0 ? '+' : ''}
                                            {score.score}
                                        </strong>
                                    </li>
                                ))}
                            </ul>
                        </article>
                    ))}
                </div>
            </section>
            <section className="settings-section formats-section">
                <div className="section-heading">
                    <h2>Custom Formats</h2>
                    <Button
                        onClick={() =>
                            setEditFormat({ name: '', matchMode: 'All', rules: [{ ...defaultRule }] })
                        }
                    >
                        <Plus size={17} />
                        Add format
                    </Button>
                </div>
                <div className="table-wrap">
                    <table>
                        <thead>
                            <tr>
                                <th>Name</th>
                                <th>Match mode</th>
                                <th>Rules</th>
                                <th>Actions</th>
                            </tr>
                        </thead>
                        <tbody>
                            {formats.data?.map((format) => (
                                <tr key={format.id}>
                                    <td>{String(format.name)}</td>
                                    <td>{label(String(format.matchMode))}</td>
                                    <td>{(format.rules as unknown[]).length}</td>
                                    <td>
                                        <div className="actions">
                                            <Button
                                                className="icon-button"
                                                aria-label={`${'Edit'}: ${format.name}`}
                                                onClick={() => setEditFormat({ ...format })}
                                            >
                                                <Pencil size={17} />
                                            </Button>
                                            <Button
                                                className="icon-button"
                                                aria-label={`${'Remove'}: ${format.name}`}
                                                onClick={() =>
                                                    setRemove({
                                                        path: `custom-formats/${format.id}`,
                                                        name: String(format.name),
                                                    })
                                                }
                                            >
                                                <Trash2 size={17} />
                                            </Button>
                                        </div>
                                    </td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            </section>
            {view === 'profiles' && editProfile && (
                <Editor
                    title="Quality profile"
                    initial={editProfile}
                    fields={schema.profileFields}
                    onClose={() => setEditProfile(undefined)}
                    onSave={(values) =>
                        api(editProfile.id ? `profiles/${editProfile.id}` : 'profiles', {
                            method: editProfile.id ? 'PUT' : 'POST',
                            body: {
                                ...payload(schema.profileFields, values),
                                platformId: Number(values.platformId),
                                formats: (values.formats as FormatScore[]).map((item) => ({
                                    customFormatId: Number(item.customFormatId),
                                    score: Number(item.score),
                                })),
                            },
                        })
                    }
                >
                    {(values, setValues) => (
                        <div className="rule-editor">
                            <Field label="Platform">
                                <select
                                    required
                                    value={String(values.platformId ?? '')}
                                    onChange={(event) =>
                                        setValues({ ...values, platformId: Number(event.target.value) })
                                    }
                                >
                                    <option value="" disabled>
                                        Select
                                    </option>
                                    {platforms.data?.map((platform) => (
                                        <option key={platform.id} value={platform.id}>
                                            {platform.name}
                                        </option>
                                    ))}
                                </select>
                            </Field>
                            <h3>Format scores</h3>
                            {(values.formats as FormatScore[]).map((item, index) => (
                                <div className="score-editor" key={index}>
                                    <Field label="Format">
                                        <select
                                            required
                                            value={item.customFormatId || ''}
                                            onChange={(event) =>
                                                setValues({
                                                    ...values,
                                                    formats: (values.formats as FormatScore[]).map(
                                                        (score, i) =>
                                                            i === index
                                                                ? {
                                                                      ...score,
                                                                      customFormatId: Number(
                                                                          event.target.value,
                                                                      ),
                                                                  }
                                                                : score,
                                                    ),
                                                })
                                            }
                                        >
                                            <option value="" disabled>
                                                Select
                                            </option>
                                            {formats.data?.map((format) => (
                                                <option
                                                    disabled={(values.formats as FormatScore[]).some(
                                                        (score, i) =>
                                                            i !== index && score.customFormatId === format.id,
                                                    )}
                                                    key={format.id}
                                                    value={format.id}
                                                >
                                                    {String(format.name)}
                                                </option>
                                            ))}
                                        </select>
                                    </Field>
                                    <Field label="Score">
                                        <input
                                            type="number"
                                            required
                                            min={-2147483648}
                                            max={2147483647}
                                            value={item.score}
                                            onChange={(event) =>
                                                setValues({
                                                    ...values,
                                                    formats: (values.formats as FormatScore[]).map(
                                                        (score, i) =>
                                                            i === index
                                                                ? { ...score, score: event.target.value }
                                                                : score,
                                                    ),
                                                })
                                            }
                                        />
                                    </Field>
                                    <Button
                                        aria-label="Remove format"
                                        onClick={() =>
                                            setValues({
                                                ...values,
                                                formats: (values.formats as FormatScore[]).filter(
                                                    (_, i) => i !== index,
                                                ),
                                            })
                                        }
                                    >
                                        <Trash2 size={17} />
                                    </Button>
                                </div>
                            ))}
                            <Button
                                disabled={
                                    (values.formats as FormatScore[]).length >= (formats.data?.length ?? 0)
                                }
                                onClick={() =>
                                    setValues({
                                        ...values,
                                        formats: [
                                            ...(values.formats as FormatScore[]),
                                            { customFormatId: 0, score: 0 },
                                        ],
                                    })
                                }
                            >
                                <Plus size={17} />
                                Add format
                            </Button>
                        </div>
                    )}
                </Editor>
            )}
            {view === 'formats' && editFormat && (
                <Editor
                    title="Custom Format"
                    initial={editFormat}
                    fields={schema.formatFields}
                    onClose={() => setEditFormat(undefined)}
                    onSave={(values) =>
                        api(editFormat.id ? `custom-formats/${editFormat.id}` : 'custom-formats', {
                            method: editFormat.id ? 'PUT' : 'POST',
                            body: {
                                ...payload(schema.formatFields, values),
                                rules: (values.rules as FormatRule[]).map(
                                    ({ field, operator, value, negate, required }) => ({
                                        field,
                                        operator,
                                        value,
                                        negate,
                                        required,
                                    }),
                                ),
                            },
                        })
                    }
                >
                    {(values, setValues) => (
                        <div className="rule-editor">
                            <h3>Rules</h3>
                            {(values.rules as FormatRule[]).map((rule, index) => (
                                <div className="rule-card" key={index}>
                                    <Fields
                                        fields={[
                                            schema.field('field', 'Field', {
                                                type: 'select',
                                                options: [
                                                    'Region',
                                                    'Language',
                                                    'Extension',
                                                    'ReleaseTitle',
                                                    'Revision',
                                                    'Status',
                                                    'ContentKind',
                                                    'Serial',
                                                    'TitleId',
                                                ],
                                            }),
                                            schema.field('operator', 'Operator', {
                                                type: 'select',
                                                options: [
                                                    'Equals',
                                                    'Contains',
                                                    'Regex',
                                                    'GreaterThanOrEqual',
                                                ],
                                            }),
                                            schema.field('value', 'Value', {
                                                required: true,
                                                maxLength: 2000,
                                            }),
                                            schema.field('negate', 'Negate', { type: 'boolean' }),
                                            schema.field('required', 'Required match', { type: 'boolean' }),
                                        ]}
                                        values={rule as unknown as Values}
                                        onChange={(next) =>
                                            setValues({
                                                ...values,
                                                rules: (values.rules as FormatRule[]).map((item, i) =>
                                                    i === index ? next : item,
                                                ),
                                            })
                                        }
                                    />
                                    <Button
                                        disabled={(values.rules as FormatRule[]).length <= 1}
                                        onClick={() =>
                                            setValues({
                                                ...values,
                                                rules: (values.rules as FormatRule[]).filter(
                                                    (_, i) => i !== index,
                                                ),
                                            })
                                        }
                                    >
                                        Remove rule
                                    </Button>
                                </div>
                            ))}
                            <Button
                                disabled={(values.rules as FormatRule[]).length >= 100}
                                onClick={() =>
                                    setValues({
                                        ...values,
                                        rules: [...(values.rules as FormatRule[]), { ...defaultRule }],
                                    })
                                }
                            >
                                <Plus size={17} />
                                Add rule
                            </Button>
                        </div>
                    )}
                </Editor>
            )}
            {remove && (
                <Confirm
                    title="Remove entry?"
                    text={`${remove.name}. ${'Linked games or profiles may prevent this action.'}`}
                    onClose={() => setRemove(undefined)}
                    onConfirm={() => api(remove.path, { method: 'DELETE' })}
                />
            )}
        </div>
    );
}
function ConnectSettings() {
    const toast = useToast();
    const data = useResource<Row[]>('webhooks');
    const [edit, setEdit] = useState<Values>();
    const [remove, setRemove] = useState<Row>();
    return (
        <section className="settings-section">
            <div className="section-heading">
                <div>
                    <h2>Notifications</h2>
                </div>
                <Button
                    onClick={() =>
                        setEdit({
                            name: '',
                            kind: 'Discord',
                            enabled: true,
                            events: ['Grabbed', 'Imported', 'ImportFailed', 'Upgraded', 'DownloadFailed'],
                        })
                    }
                >
                    <Plus size={17} />
                    Add webhook
                </Button>
            </div>
            <ErrorBox error={data.error} retry={data.reload} />
            {!data.data && data.loading ? (
                <Loading />
            ) : data.data?.length === 0 ? (
                <Empty title="No connections yet" />
            ) : (
                <div className="table-wrap">
                    <table>
                        <thead>
                            <tr>
                                <th>Name</th>
                                <th>Type</th>
                                <th>Events</th>
                                <th>Status</th>
                                <th>Actions</th>
                            </tr>
                        </thead>
                        <tbody>
                            {data.data?.map((item) => (
                                <tr key={item.id}>
                                    <td>{String(item.name)}</td>
                                    <td>{label(String(item.kind))}</td>
                                    <td>{(item.events as string[]).map(label).join(', ')}</td>
                                    <td>
                                        <Badge tone={item.enabled ? 'good' : ''}>
                                            {item.enabled ? 'Enabled' : 'Disabled'}
                                        </Badge>
                                    </td>
                                    <td>
                                        <div className="actions">
                                            <Action
                                                run={async () => {
                                                    await api(`webhooks/${item.id}/test`, { method: 'POST' });
                                                    toast('Test notification sent.');
                                                }}
                                            >
                                                Test
                                            </Action>
                                            <Button
                                                className="icon-button"
                                                aria-label="Edit"
                                                onClick={() => setEdit(item)}
                                            >
                                                <Pencil size={17} />
                                            </Button>
                                            <Button
                                                className="icon-button"
                                                aria-label="Remove"
                                                onClick={() => setRemove(item)}
                                            >
                                                <Trash2 size={17} />
                                            </Button>
                                        </div>
                                    </td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {edit && (
                <Editor
                    title="Webhook"
                    initial={edit}
                    fields={schema.webhookFields}
                    onClose={() => setEdit(undefined)}
                    onSave={(values) =>
                        api(edit.id ? `webhooks/${edit.id}` : 'webhooks', {
                            method: edit.id ? 'PUT' : 'POST',
                            body: { ...payload(schema.webhookFields, values), events: values.events },
                        })
                    }
                >
                    {(values, setValues) => (
                        <>
                            <fieldset className="events-fieldset">
                                <legend>Events</legend>
                                {['Grabbed', 'Imported', 'ImportFailed', 'Upgraded', 'DownloadFailed'].map(
                                    (event) => (
                                        <label key={event} className="check">
                                            <input
                                                type="checkbox"
                                                checked={(values.events as string[]).includes(event)}
                                                onChange={(e) =>
                                                    setValues({
                                                        ...values,
                                                        events: e.target.checked
                                                            ? [...(values.events as string[]), event]
                                                            : (values.events as string[]).filter(
                                                                  (item) => item !== event,
                                                              ),
                                                    })
                                                }
                                            />
                                            {label(event)}
                                        </label>
                                    ),
                                )}
                            </fieldset>
                            <details>
                                <summary>Generic webhook payload</summary>
                                <pre className="mono">{`{"eventType":"Imported","occurredAtUtc":"2026-11-27T12:00:00Z","game":{"title":"Example"},"release":{"title":"Example (Europe)"}}`}</pre>
                            </details>
                        </>
                    )}
                </Editor>
            )}
            {remove && (
                <Confirm
                    title="Remove webhook?"
                    text={String(remove.name)}
                    onClose={() => setRemove(undefined)}
                    onConfirm={() => api(`webhooks/${remove.id}`, { method: 'DELETE' })}
                />
            )}
        </section>
    );
}
function GeneralSettings() {
    const runtime = useResource<RuntimeSettings>('settings/runtime');
    return (
        <>
            <ErrorBox error={runtime.error} retry={runtime.reload} />
            <SettingsForm
                sections={[
                    {
                        title: 'Host',
                        fields: [...schema.hostFields, ...schema.mediaLinkFields],
                        beforeFields: runtime.data && <HostDetails runtime={runtime.data} />,
                        preview: () =>
                            runtime.data && (
                                <Field
                                    label="HTTPS listener"
                                    hint="TLS on the Ludus server itself. A reverse proxy can terminate TLS separately."
                                >
                                    <input
                                        type="checkbox"
                                        checked={runtime.data.listeners.some(
                                            ({ scheme }) => scheme === 'https',
                                        )}
                                        disabled
                                    />
                                </Field>
                            ),
                    },
                    { title: 'Security', content: <SecuritySettings /> },
                    {
                        title: 'Logging',
                        content: (
                            <SettingsLinks title="Logging">
                                <Link className="button" to="/system/logs">
                                    View logs
                                </Link>
                            </SettingsLinks>
                        ),
                    },
                    {
                        title: 'Updates',
                        content: (
                            <SettingsLinks title="Updates">
                                <Link className="button" to="/system">
                                    View installed version
                                </Link>
                                <a
                                    className="button"
                                    href="https://github.com/agzina0sicim/ludus#sicherungen-restore-und-updates"
                                >
                                    Update instructions
                                </a>
                            </SettingsLinks>
                        ),
                    },
                    {
                        title: 'Scheduled Tasks',
                        fields: schema.taskIntervalFields,
                    },
                    {
                        title: 'Backups',
                        fields: schema.backupFields,
                        beforeFields: runtime.data && (
                            <Field label="Folder" hint="Location of automatic backups on the Ludus server.">
                                <input readOnly value={runtime.data.backupDirectory} />
                            </Field>
                        ),
                    },
                ]}
            />
        </>
    );
}
type RuntimeSettings = {
    listeners: { host: string; port: number | null; scheme: string }[];
    allowedHosts: string[];
    urlBase: string;
    backupDirectory: string;
};
function HostDetails({ runtime }: { runtime: RuntimeSettings }) {
    const hosts = [...new Set(runtime.listeners.map(({ host }) => host))];
    const ports = [...new Set(runtime.listeners.flatMap(({ port }) => (port === null ? [] : [port])))];
    return (
        <>
            <Field label="Bind address" hint="Listening addresses from the server configuration.">
                <input readOnly value={hosts.join(', ')} />
            </Field>
            <Field label="Port number" hint="Listening ports from the server configuration.">
                <input readOnly value={ports.join(', ')} />
            </Field>
            <Field label="URL base" hint="An empty value means Ludus is served from the root path.">
                <input readOnly value={runtime.urlBase} />
            </Field>
            <Field
                label="Allowed hosts"
                hint="Example: ludus, ludus.example.com, 192.168.0.100. An empty value allows all hostnames."
            >
                <input readOnly value={runtime.allowedHosts.join(', ')} />
            </Field>
        </>
    );
}
function SettingsLinks({ title, children }: { title: string; children: ReactNode }) {
    return (
        <section className="settings-section">
            <h2>{title}</h2>
            <div className="settings-form">
                <div className="actions section-footer">{children}</div>
            </div>
        </section>
    );
}
function UiSettings() {
    const example = new Date('2026-11-23T17:45:00Z');
    return (
        <SettingsForm
            sections={[
                {
                    title: 'Date display',
                    fields: schema.dateDisplayFields,
                    preview: (values) => {
                        const display = {
                            shortDateFormat: String(values.shortDateFormat),
                            longDateFormat: String(values.longDateFormat),
                            use12HourTime: Boolean(values.use12HourTime),
                        };
                        return (
                            <div className="panel">
                                <h3>Preview</h3>
                                <p>
                                    {dateOnly(example, 'short', display)} ·{' '}
                                    {dateOnly(example, 'long', display)} · {timeOnly(example, display)}
                                </p>
                            </div>
                        );
                    },
                },
            ]}
        />
    );
}
function SecuritySettings() {
    const data = useResource<Values>('auth/security');
    const [changes, setChanges] = useState<Values>({});
    const [password, setPassword] = useState('');
    const [passwordConfirmation, setPasswordConfirmation] = useState('');
    const [validatePassword, setValidatePassword] = useState(false);
    const [confirm, setConfirm] = useState(false);
    const values = { ...data.data, ...changes };
    const passwordsMatch = password === passwordConfirmation;
    return (
        <>
            <ErrorBox error={data.error} retry={data.reload} />
            {data.data ? (
                <form
                    onSubmit={(event) => {
                        event.preventDefault();
                        setValidatePassword(true);
                        if (passwordsMatch) setConfirm(true);
                    }}
                >
                    <section className="settings-section">
                        <h2>Security</h2>
                        <div className="settings-form">
                            <Fields fields={schema.loginFields} values={values} onChange={setChanges} />
                            <Field
                                label="Password"
                                hint="Use at least 12 characters. Leave empty to keep your current password. A new username requires a new password."
                            >
                                <input
                                    type="password"
                                    autoComplete="new-password"
                                    minLength={12}
                                    maxLength={1024}
                                    required={values.username !== data.data.username}
                                    value={password}
                                    onChange={(event) => setPassword(event.target.value)}
                                />
                            </Field>
                            <Field
                                label="Password confirmation"
                                hint={
                                    validatePassword && !passwordsMatch
                                        ? 'Passwords must match.'
                                        : 'Enter the new password again.'
                                }
                            >
                                <input
                                    type="password"
                                    autoComplete="new-password"
                                    maxLength={1024}
                                    required={password.length > 0}
                                    aria-invalid={validatePassword && !passwordsMatch}
                                    value={passwordConfirmation}
                                    onChange={(event) => setPasswordConfirmation(event.target.value)}
                                />
                            </Field>
                            <ApiKeySettings />
                        </div>
                    </section>
                    <section className="settings-section">
                        <h2>Proxy</h2>
                        <div className="settings-form">
                            <Fields
                                compact
                                fields={schema.proxyFields}
                                values={values}
                                onChange={setChanges}
                            />
                            <div className="section-footer">
                                <Button type="submit" variant="primary">
                                    Save security settings
                                </Button>
                            </div>
                        </div>
                    </section>
                </form>
            ) : (
                <section className="settings-section">
                    <h2>Security</h2>
                    {data.loading && <Loading />}
                </section>
            )}
            {confirm && (
                <Confirm
                    title="Save and sign out?"
                    text="All browsers must sign in again. Basic uses the native browser dialog and must only be used over HTTPS."
                    onClose={() => setConfirm(false)}
                    onConfirm={async () => {
                        await api('auth/security', {
                            method: 'PUT',
                            body: { ...payload(schema.securityFields, values), password: password || null },
                        });
                        setPassword('');
                        setPasswordConfirmation('');
                        resetCsrf();
                        window.dispatchEvent(new Event('ludus:unauthorized'));
                    }}
                />
            )}
        </>
    );
}
function ApiKeySettings() {
    const toast = useToast();
    const [key, setKey] = useState('');
    const [confirm, setConfirm] = useState(false);
    return (
        <>
            <Field label="API Key" hint="Used by external applications to connect to Ludus.">
                <input
                    readOnly
                    value={key}
                    placeholder="Hidden"
                    autoComplete="off"
                    onFocus={(event) => event.target.select()}
                />
                <div className="actions">
                    {key ? (
                        <>
                            <Action
                                run={async () => {
                                    await navigator.clipboard.writeText(key);
                                    toast('API key copied.');
                                }}
                            >
                                Copy
                            </Action>
                            <Button onClick={() => setKey('')}>Hide</Button>
                        </>
                    ) : (
                        <Action
                            run={async () => {
                                setKey((await api<{ apiKey: string }>('auth/api-key')).apiKey);
                            }}
                        >
                            Show API key
                        </Action>
                    )}
                    <Button variant="danger" onClick={() => setConfirm(true)}>
                        Reset API key
                    </Button>
                </div>
            </Field>
            {confirm && (
                <Confirm
                    title="Reset API key?"
                    text="External applications will need the new key."
                    onClose={() => setConfirm(false)}
                    onConfirm={async () => {
                        const result = await api<{ apiKey: string }>('auth/api-key/reset', {
                            method: 'POST',
                        });
                        setKey(result.apiKey);
                        toast('New API key created. Update external applications now.');
                        resetCsrf();
                        window.dispatchEvent(new Event('ludus:unauthorized'));
                    }}
                />
            )}
        </>
    );
}
