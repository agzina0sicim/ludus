import { useState } from 'react';
import { Link, Navigate, Route, Routes } from 'react-router-dom';
import { Download, RefreshCw, Trash2 } from 'lucide-react';
import { api } from '../api';
import { useResource } from '../hooks';
import { bytes, date } from '../display';
import { Action, Badge, Button, Confirm, ErrorBox, Loading, Modal, Pager } from '../ui';
import type { History, Page, QueueItem, Row } from '../types';
import { LibraryRunPanel, startLibraryRun } from './LibraryRun';

export default function ActivityPage() {
    return (
        <section className="admin-page compact-page">
            <Routes>
                <Route index element={<Queue />} />
                <Route path="history" element={<HistoryTable />} />
                <Route path="blocklist" element={<Blocklist />} />
                <Route path="*" element={<Navigate replace to="/activity" />} />
            </Routes>
        </section>
    );
}
function ListToolbar({
    title,
    reload,
    embedded = false,
}: {
    title: string;
    reload: () => void;
    embedded?: boolean;
}) {
    return (
        <header className={embedded ? 'section-heading' : 'view-toolbar'}>
            {embedded ? <h3>{title}</h3> : <h1 className="sr-only">{title}</h1>}
            <Button onClick={reload}>
                <RefreshCw size={16} />
                Refresh
            </Button>
        </header>
    );
}
function Queue() {
    const data = useResource<QueueItem[]>('activity/queue', 15000);
    const [remove, setRemove] = useState<QueueItem>();
    const [review, setReview] = useState<QueueItem>();
    return (
        <>
            <ListToolbar title="Queue" reload={data.reload} />
            <ErrorBox error={data.error} retry={data.reload} />
            {!data.data && data.loading ? (
                <Loading />
            ) : data.data?.length === 0 ? (
                <p className="compact-empty">The queue is empty.</p>
            ) : (
                <div className="table-wrap">
                    <table>
                        <thead>
                            <tr>
                                <th>Release</th>
                                <th>Status</th>
                                <th>Progress</th>
                                <th>Speed</th>
                                <th>ETA</th>
                                <th>Actions</th>
                            </tr>
                        </thead>
                        <tbody>
                            {data.data?.map((item) => (
                                <tr key={item.id}>
                                    <td className="title-cell">
                                        <Link to={`/games/${item.gameId}`}>{item.releaseTitle}</Link>
                                        {item.failureCode && (
                                            <small className="danger-text">{item.failureCode}</small>
                                        )}
                                        {item.cleanupPending && <small>Cleanup pending</small>}
                                        {item.replacementSearchPending && (
                                            <small>Replacement search pending</small>
                                        )}
                                    </td>
                                    <td>
                                        <Badge value={item.status} />
                                    </td>
                                    <td>
                                        <progress
                                            aria-label="Download progress"
                                            max={Math.max(1, item.size)}
                                            value={Math.max(0, Math.min(item.downloadedBytes, item.size))}
                                        />
                                        <small>
                                            {bytes(item.downloadedBytes)} / {bytes(item.size)}
                                        </small>
                                    </td>
                                    <td>{bytes(item.speedBytesPerSecond)}/s</td>
                                    <td>
                                        {item.etaSeconds == null || item.etaSeconds < 0
                                            ? '—'
                                            : `${Math.floor(item.etaSeconds / 3600)}h ${Math.floor((item.etaSeconds % 3600) / 60)}m`}
                                    </td>
                                    <td>
                                        {item.status === 'Completed' && (
                                            <Button
                                                aria-label="Import manually"
                                                onClick={() => setReview(item)}
                                            >
                                                <Download size={18} />
                                                Preview import
                                            </Button>
                                        )}
                                        {item.status === 'Importing' && (
                                            <Action
                                                run={() =>
                                                    api(`activity/queue/${item.id}/import`, {
                                                        method: 'POST',
                                                    })
                                                }
                                            >
                                                Resume import
                                            </Action>
                                        )}
                                        <Button
                                            className="icon-button"
                                            aria-label="Remove download"
                                            disabled={item.status === 'Importing'}
                                            onClick={() => setRemove(item)}
                                        >
                                            <Trash2 size={18} />
                                        </Button>
                                    </td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {remove && (
                <Confirm
                    title="Remove download?"
                    text={`${remove.releaseTitle}. ${'Removes the job from the client and Ludus. Downloaded files are retained.'}`}
                    onClose={() => setRemove(undefined)}
                    onConfirm={() => api(`activity/queue/${remove.id}`, { method: 'DELETE' })}
                />
            )}
            {review && (
                <ImportPreview
                    item={review}
                    onClose={() => {
                        setReview(undefined);
                        data.reload();
                    }}
                />
            )}
        </>
    );
}
function ImportPreview({ item, onClose }: { item: QueueItem; onClose: () => void }) {
    const storageKey = 'ludus.importRun.' + item.id;
    const [id, setId] = useState(() => sessionStorage.getItem(storageKey) ?? '');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState<unknown>();
    const save = (next: string) => {
        setId(next);
        if (next) sessionStorage.setItem(storageKey, next);
        else sessionStorage.removeItem(storageKey);
    };
    return (
        <Modal title="Preview import" onClose={onClose} busy={busy}>
            <p>{item.releaseTitle}</p>
            {id ? (
                <LibraryRunPanel key={id} id={id} onRun={save} onReset={() => save('')} onClose={onClose} />
            ) : (
                <>
                    <ErrorBox error={error} />
                    <div className="dialog-actions">
                        <Button onClick={onClose}>Cancel</Button>
                        <Button
                            variant="primary"
                            busy={busy}
                            onClick={async () => {
                                setBusy(true);
                                setError(undefined);
                                try {
                                    save((await startLibraryRun({ downloadId: item.id })).id);
                                } catch (reason) {
                                    setError(reason);
                                } finally {
                                    setBusy(false);
                                }
                            }}
                        >
                            Preview files
                        </Button>
                    </div>
                </>
            )}
        </Modal>
    );
}
export function HistoryTable({ gameId }: { gameId?: number }) {
    const [page, setPage] = useState(1);
    const data = useResource<Page<History>>(
        `activity/history?page=${page}&pageSize=50${gameId ? `&gameId=${gameId}` : ''}`,
        30000,
    );
    return (
        <>
            <ListToolbar title={gameId ? 'Events' : 'History'} reload={data.reload} embedded={!!gameId} />
            <ErrorBox error={data.error} retry={data.reload} />
            {data.loading && !data.data ? (
                <Loading />
            ) : data.data?.items.length === 0 ? (
                <p className="compact-empty">No history yet</p>
            ) : (
                <div className="table-wrap">
                    <table>
                        <thead>
                            <tr>
                                <th>Event</th>
                                <th>Game / release</th>
                                <th>Score</th>
                                <th>Time</th>
                            </tr>
                        </thead>
                        <tbody>
                            {data.data?.items.map((item) => (
                                <tr key={item.id}>
                                    <td>
                                        <Badge value={item.event} />
                                    </td>
                                    <td className="title-cell">
                                        {item.gameId ? (
                                            <Link to={`/games/${item.gameId}`}>{item.gameTitle}</Link>
                                        ) : (
                                            item.gameTitle
                                        )}
                                        <small>{item.releaseTitle}</small>
                                        {item.message && (
                                            <details>
                                                <summary>Details</summary>
                                                <p>{item.message}</p>
                                            </details>
                                        )}
                                    </td>
                                    <td>{item.score ?? '—'}</td>
                                    <td>{date(item.createdAtUtc)}</td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {data.data && (data.data.total > 0 || page > 1) && (
                <Pager page={page} total={data.data.total} pageSize={50} onChange={setPage} />
            )}
        </>
    );
}
function Blocklist() {
    const data = useResource<Row[]>('activity/blocklist', 60000);
    const [remove, setRemove] = useState<Row>();
    return (
        <>
            <ListToolbar title="Blocklist" reload={data.reload} />
            <ErrorBox error={data.error} retry={data.reload} />
            {!data.data && data.loading ? (
                <Loading />
            ) : data.data?.length === 0 ? (
                <p className="compact-empty">No blocked releases</p>
            ) : (
                <div className="table-wrap">
                    <table>
                        <thead>
                            <tr>
                                <th>Release</th>
                                <th>Restriction</th>
                                <th>Reason</th>
                                <th>Expires</th>
                                <th>Actions</th>
                            </tr>
                        </thead>
                        <tbody>
                            {data.data?.map((item) => (
                                <tr key={item.id}>
                                    <td className="title-cell">{String(item.releaseTitle)}</td>
                                    <td>
                                        <Badge value={String(item.kind)} />
                                    </td>
                                    <td>{String(item.reasonCode)}</td>
                                    <td>
                                        {item.expiresAtUtc ? (
                                            <>
                                                {date(item.expiresAtUtc)}
                                                {new Date(String(item.expiresAtUtc)).valueOf() <
                                                    Date.now() && <small>Expired</small>}
                                            </>
                                        ) : (
                                            'Never'
                                        )}
                                    </td>
                                    <td>
                                        <Button onClick={() => setRemove(item)}>Remove</Button>
                                    </td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {remove && (
                <Confirm
                    title="Remove restriction?"
                    text="This release can be selected automatically again."
                    onClose={() => setRemove(undefined)}
                    onConfirm={() => api(`activity/blocklist/${remove.id}`, { method: 'DELETE' })}
                />
            )}
        </>
    );
}
