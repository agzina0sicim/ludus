import { useEffect, useState } from 'react';
import { Download, Play, RefreshCw, Trash2 } from 'lucide-react';
import { Navigate, Route, Routes } from 'react-router-dom';
import { api, query } from '../api';
import { useResource } from '../hooks';
import { bytes, date, label } from '../display';
import { Action, Badge, Button, Confirm, Empty, ErrorBox, Field, Loading, Modal, useToast } from '../ui';
import type { HealthIssue, Row } from '../types';
import { ScanDialog } from './Library';

export default function SystemPage() {
    return (
        <section className="admin-page compact-page">
            <h1 className="sr-only">System</h1>
            <Routes>
                <Route index element={<Health />} />
                <Route path="tasks" element={<Tasks />} />
                <Route path="backups" element={<Backups />} />
                <Route path="logs" element={<Logs />} />
                <Route path="*" element={<Navigate replace to="/system" />} />
            </Routes>
        </section>
    );
}
const healthMessages: Record<string, string> = {
    RootNotWritable: 'Root folder is not writable.',
    NoDownloadClient: 'No active download client configured.',
    DownloadClientUnavailable: 'Download client is unavailable.',
    NoRssIndexer: 'No active RSS indexer configured.',
    IndexerUnavailable: 'Indexer is unavailable.',
    MetadataUnavailable: 'Metadata provider is unavailable. Check credentials.',
    MetadataNotConfigured: 'Metadata provider is not configured.',
    MetadataSystemMappingMissing: 'This platform is missing its provider system ID.',
    RemotePathMappingMissing: 'A download path cannot be accessed locally. Check remote path mappings.',
};
function Health() {
    const toast = useToast();
    const health = useResource<HealthIssue[]>('system/health', 60000);
    const info = useResource<Record<string, string>>('system/info');
    return (
        <>
            <div className="view-toolbar">
                <h2>System health</h2>
                <Action
                    run={async () => {
                        await api('system/health/check', { method: 'POST' });
                        toast('Health check complete.');
                    }}
                >
                    <RefreshCw size={17} />
                    Check now
                </Action>
            </div>
            <ErrorBox
                error={health.error || info.error}
                retry={() => {
                    health.reload();
                    info.reload();
                }}
            />
            {health.loading && !health.data ? (
                <Loading />
            ) : health.data?.length === 0 ? (
                <div className="notice success">No active health warnings.</div>
            ) : (
                <div className="table-wrap">
                    <table aria-label="Health messages">
                        <thead>
                            <tr>
                                <th>Severity</th>
                                <th>Message</th>
                                <th>Last checked</th>
                            </tr>
                        </thead>
                        <tbody>
                            {health.data?.map((issue) => (
                                <tr key={issue.id}>
                                    <td>
                                        <Badge value={issue.severity} />
                                    </td>
                                    <td>
                                        {healthMessages[issue.code]
                                            ? healthMessages[issue.code]
                                            : issue.message}
                                        <small>
                                            {issue.resourceKey} · {issue.code}
                                        </small>
                                    </td>
                                    <td>{date(issue.lastCheckedAtUtc)}</td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            <section className="settings-section">
                <h2>System information</h2>
                {info.data && (
                    <dl className="system-facts panel">
                        {[
                            ['version', 'Version'],
                            ['runtime', '.NET Runtime'],
                            ['os', 'Operating system'],
                            ['database', 'Database'],
                            ['journalMode', 'Journal mode'],
                            ['schema', 'Schema'],
                            ['startedAtUtc', 'Started'],
                        ].map(([key, name]) => (
                            <div key={key}>
                                <dt>{name}</dt>
                                <dd>{key === 'startedAtUtc' ? date(info.data?.[key]) : info.data?.[key]}</dd>
                            </div>
                        ))}
                    </dl>
                )}
            </section>
        </>
    );
}
function Tasks() {
    const toast = useToast();
    const data = useResource<{ scheduled: Row[]; pending: string[]; recent: Row[] }>('system/tasks', 15000);
    const [scan, setScan] = useState(false);
    return (
        <>
            <div className="view-toolbar">
                <h2>Scheduled tasks</h2>
                <Button onClick={() => setScan(true)}>Targeted library scan</Button>
            </div>
            <ErrorBox error={data.error} retry={data.reload} />
            {data.loading && !data.data ? (
                <Loading />
            ) : (
                <div className="table-wrap">
                    <table>
                        <thead>
                            <tr>
                                <th>Task</th>
                                <th>Status</th>
                                <th>Last completed</th>
                                <th>Next run</th>
                                <th>Actions</th>
                            </tr>
                        </thead>
                        <tbody>
                            {data.data?.scheduled.map((task) => (
                                <tr key={task.id}>
                                    <td>{label(String(task.kind))}</td>
                                    <td>
                                        <Badge tone={task.enabled ? 'good' : ''}>
                                            {task.enabled ? 'Enabled' : 'Disabled'}
                                        </Badge>
                                        {data.data?.pending.includes(String(task.kind)) && (
                                            <Badge value="Queued" />
                                        )}
                                    </td>
                                    <td>{date(task.lastCompletedAtUtc)}</td>
                                    <td>{task.enabled ? date(task.nextRunAtUtc) : '—'}</td>
                                    <td>
                                        <div className="actions">
                                            <Action
                                                disabled={data.data?.pending.includes(String(task.kind))}
                                                run={async () => {
                                                    const result = await api<{ queued: boolean }>(
                                                        `system/tasks/${task.kind}/run`,
                                                        { method: 'POST' },
                                                    );
                                                    toast(
                                                        result.queued
                                                            ? 'Task queued.'
                                                            : 'Task is already queued or running.',
                                                    );
                                                }}
                                            >
                                                <Play size={16} />
                                                Run
                                            </Action>
                                            <Action
                                                run={() =>
                                                    api(`system/tasks/${task.kind}`, {
                                                        method: 'PUT',
                                                        body: { enabled: !task.enabled },
                                                    })
                                                }
                                            >
                                                {task.enabled ? 'Disable' : 'Enable'}
                                            </Action>
                                        </div>
                                    </td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            <section className="settings-section">
                <h2>Recent runs</h2>
                <div className="table-wrap">
                    <table>
                        <thead>
                            <tr>
                                <th>Task</th>
                                <th>Status</th>
                                <th>Started</th>
                                <th>Finished</th>
                                <th>Error code</th>
                            </tr>
                        </thead>
                        <tbody>
                            {data.data?.recent.map((run) => (
                                <tr key={run.id}>
                                    <td>
                                        {label(
                                            String(
                                                data.data?.scheduled.find(
                                                    (task) => task.id === run.scheduledTaskId,
                                                )?.kind ?? run.scheduledTaskId,
                                            ),
                                        )}
                                    </td>
                                    <td>
                                        <Badge value={String(run.status)} />
                                    </td>
                                    <td>{date(run.startedAtUtc)}</td>
                                    <td>{date(run.finishedAtUtc)}</td>
                                    <td>{String(run.errorCode ?? '—')}</td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            </section>
            {scan && <ScanDialog onClose={() => setScan(false)} />}
        </>
    );
}
function Backups() {
    const toast = useToast();
    const data = useResource<Row[]>('system/backups');
    const [remove, setRemove] = useState<Row>();
    const [restore, setRestore] = useState<Row>();
    const [restoring, setRestoring] = useState(false);
    const [file, setFile] = useState<File>();
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState<unknown>();
    const [inputKey, setInputKey] = useState(0);
    return (
        <>
            <div className="view-toolbar">
                <div>
                    <h2>Backups</h2>
                </div>
                <Action
                    variant="primary"
                    run={async () => {
                        await api('system/backups', { method: 'POST' });
                        toast('Backup created.');
                    }}
                >
                    <PlusIcon />
                    Create backup
                </Action>
            </div>
            <form
                className="panel upload-form"
                onSubmit={async (event) => {
                    event.preventDefault();
                    if (!file) return;
                    setBusy(true);
                    setError(undefined);
                    try {
                        await api('system/backups/import', { method: 'POST', body: file, raw: true });
                        setFile(undefined);
                        setInputKey((value) => value + 1);
                        toast('Backup imported and validated.');
                    } catch (err) {
                        setError(err);
                    } finally {
                        setBusy(false);
                    }
                }}
            >
                <Field label="Import Ludus backup (max. 9 GiB)">
                    <input
                        key={inputKey}
                        type="file"
                        required
                        accept=".zip,application/zip"
                        onChange={(event) => {
                            const selected = event.target.files?.[0];
                            event.target.setCustomValidity(
                                selected && selected.size > 9663676416 ? 'Maximum 9 GiB.' : '',
                            );
                            setFile(selected);
                        }}
                    />
                </Field>
                <Button type="submit" busy={busy}>
                    Import
                </Button>
            </form>
            <ErrorBox error={error || data.error} retry={data.reload} />
            {data.loading && !data.data ? (
                <Loading />
            ) : data.data?.length === 0 ? (
                <Empty title="No backups yet" />
            ) : (
                <div className="table-wrap">
                    <table>
                        <thead>
                            <tr>
                                <th>Backup</th>
                                <th>Created</th>
                                <th>Size</th>
                                <th>Actions</th>
                            </tr>
                        </thead>
                        <tbody>
                            {data.data?.map((item) => (
                                <tr key={item.id}>
                                    <td className="title-cell">
                                        {String(item.relativePath)}
                                        <small>
                                            {item.scheduled ? 'Scheduled' : 'Manual'} · v
                                            {String(item.applicationVersion)}
                                        </small>
                                    </td>
                                    <td>{date(item.createdAtUtc)}</td>
                                    <td>{bytes(Number(item.size))}</td>
                                    <td>
                                        <div className="actions">
                                            <a
                                                className="button"
                                                href={`/api/v1/system/backups/${item.id}/download`}
                                                download
                                            >
                                                <Download size={17} />
                                                Download
                                            </a>
                                            <Button onClick={() => setRestore(item)}>Restore</Button>
                                            <Button
                                                className="icon-button"
                                                aria-label="Delete backup"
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
                    title="Permanently delete backup?"
                    text={String(remove.relativePath)}
                    onClose={() => setRemove(undefined)}
                    onConfirm={() => api(`system/backups/${remove.id}`, { method: 'DELETE' })}
                />
            )}
            {restore && (
                <Confirm
                    title="Restore backup?"
                    text={`${String(restore.relativePath)}. ${'Replaces the database, configuration, and keys on next startup. Ludus will stop; Docker/systemd must restart it. Current settings are overwritten; ROM files are retained.'}`}
                    onClose={() => setRestore(undefined)}
                    onConfirm={async () => {
                        await api(`system/backups/${restore.id}/restore`, { method: 'POST' });
                        setRestoring(true);
                    }}
                />
            )}
            {restoring && <RestoreStatus />}
        </>
    );
}
function PlusIcon() {
    return (
        <span aria-hidden="true" className="plus-icon">
            +
        </span>
    );
}
function RestoreStatus() {
    const [ready, setReady] = useState(false);
    useEffect(() => {
        const controller = new AbortController();
        let inFlight = false;
        const start = Date.now();
        const timer = setInterval(async () => {
            if (inFlight || Date.now() - start < 5000) return;
            inFlight = true;
            try {
                const response = await fetch('/api/v1/system/status', {
                    cache: 'no-store',
                    signal: controller.signal,
                });
                if (response.ok && !controller.signal.aborted) setReady(true);
            } catch {
                /* The server is expected to be offline during restore. */
            } finally {
                inFlight = false;
            }
        }, 3000);
        return () => {
            clearInterval(timer);
            controller.abort();
        };
    }, []);
    return (
        <Modal title="Restore staged" busy onClose={() => {}}>
            <p>
                {ready
                    ? 'The server is responding again. Sign in with the credentials from the backup.'
                    : 'Waiting for restart. If no process manager is active, restart Ludus on the host.'}
            </p>
            <Button variant="primary" disabled={!ready} onClick={() => location.reload()}>
                Sign in again
            </Button>
        </Modal>
    );
}
function Logs() {
    const [debug, setDebug] = useState(false);
    const [level, setLevel] = useState('');
    const [filter, setFilter] = useState('');
    const [auto, setAuto] = useState(false);
    const data = useResource<string[]>(
        `system/logs?${query({ debug: String(debug), level, limit: 1000 })}`,
        auto ? 10000 : 0,
    );
    return (
        <>
            <div className="view-toolbar">
                <h2>Logs</h2>
                <div className="actions">
                    <Button onClick={data.reload}>
                        <RefreshCw size={17} />
                        Refresh
                    </Button>
                    <a className="button" href="/api/v1/system/diagnostics" download>
                        <Download size={17} />
                        Diagnostics ZIP
                    </a>
                </div>
            </div>
            <div className="filters">
                <select
                    aria-label="Log file"
                    value={debug ? 'debug' : 'normal'}
                    onChange={(event) => setDebug(event.target.value === 'debug')}
                >
                    <option value="normal">ludus.txt</option>
                    <option value="debug">ludus.debug.txt</option>
                </select>
                <select
                    aria-label="Log level"
                    value={level}
                    onChange={(event) => setLevel(event.target.value)}
                >
                    <option value="">All levels</option>
                    {['DBG', 'INF', 'WRN', 'ERR', 'FTL'].map((item) => (
                        <option key={item}>{item}</option>
                    ))}
                </select>
                <input
                    aria-label="Filter logs"
                    placeholder="Filter text…"
                    value={filter}
                    onChange={(event) => setFilter(event.target.value)}
                />
                <label className="check">
                    <input
                        type="checkbox"
                        checked={auto}
                        onChange={(event) => setAuto(event.target.checked)}
                    />
                    Auto refresh
                </label>
            </div>
            <ErrorBox error={data.error} retry={data.reload} />
            {data.loading && !data.data ? (
                <Loading />
            ) : (
                <pre className="log-view" tabIndex={0} aria-label="Log entries">
                    {data.data
                        ?.filter((line) => line.toLocaleLowerCase().includes(filter.toLocaleLowerCase()))
                        .join('\n') || 'No matching entries.'}
                </pre>
            )}
            <p className="hint">
                The last 1,000 matching entries. Diagnostics include redacted logs without stored secrets.
            </p>
        </>
    );
}
