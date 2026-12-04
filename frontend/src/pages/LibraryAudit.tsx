import { useState } from 'react';
import { Link } from 'react-router-dom';
import { date, label } from '../display';
import { useResource } from '../hooks';
import { Badge, Button, ErrorBox, Loading, Modal, Pager } from '../ui';
import { LibraryRunPanel, type LibraryRun } from './LibraryRun';

type AuditFile = { gameId: number; gameTitle: string; rootFolderId: number; path: string; issue?: string };
type AuditPage<T> = { total: number; items: T[] };
type DuplicateGroup = { platformId: number; sha1: string; files: number; example: AuditFile };
type DiscSet = {
    groupId: string;
    discNumber?: number;
    availability: string;
    files: number;
    verifiedFiles: number;
    problems: AuditFile[];
};
type GameAuditReport = {
    availability: string;
    expectedDiscs: number;
    missingDiscs: number[];
    sets: DiscSet[];
    catalogs: { catalog: string; release: string; matched: number; missing: string[] }[];
};

const limit = 25;

export function LibraryAuditDialog({ onClose }: { onClose: () => void }) {
    const [view, setView] = useState<'duplicates' | 'conflicts' | 'runs'>('duplicates');
    const [group, setGroup] = useState<DuplicateGroup>();
    const [runId, setRunId] = useState<string>();
    const [page, setPage] = useState(1);
    const route = group
        ? 'library/duplicates/' + group.platformId + '/' + group.sha1 + '/files'
        : 'library/' + view;
    const duplicates = useResource<AuditPage<DuplicateGroup>>(
        view === 'duplicates' && !group ? pageRoute(route, page) : null,
    );
    const files = useResource<AuditPage<AuditFile>>(
        view === 'conflicts' || group ? pageRoute(route, page) : null,
    );
    const runs = useResource<LibraryRun[]>(view === 'runs' ? 'system/library/runs' : null);
    const result = view === 'duplicates' && !group ? duplicates : files;
    const switchView = (next: typeof view) => {
        setGroup(undefined);
        setRunId(undefined);
        setPage(1);
        setView(next);
    };
    return (
        <Modal title="Library audit" onClose={onClose} wide>
            <div className="actions">
                <Button aria-pressed={view === 'duplicates'} onClick={() => switchView('duplicates')}>
                    Duplicates
                </Button>
                <Button aria-pressed={view === 'conflicts'} onClick={() => switchView('conflicts')}>
                    File conflicts
                </Button>
                <Button aria-pressed={view === 'runs'} onClick={() => switchView('runs')}>
                    Run history
                </Button>
                {group && <Button onClick={() => switchView('duplicates')}>Back to groups</Button>}
            </div>
            <ErrorBox error={result.error} retry={result.reload} />
            {result.loading && !result.data && <Loading />}
            {result.data?.total === 0 && (
                <p>No {view === 'duplicates' ? 'duplicates' : 'file conflicts'} found.</p>
            )}
            {view === 'conflicts' && (
                <p className="muted">
                    The scan report shows unresolved files, including ambiguous platform or game matches.
                </p>
            )}
            {view === 'runs' &&
                (runId ? (
                    <LibraryRunPanel
                        key={runId}
                        id={runId}
                        onRun={setRunId}
                        onReset={() => setRunId(undefined)}
                        onClose={onClose}
                    />
                ) : (
                    <>
                        <ErrorBox error={runs.error} retry={runs.reload} />
                        {runs.loading && !runs.data && <Loading />}
                        {runs.data?.length === 0 && <p>No library runs recorded.</p>}
                        <ul>
                            {runs.data?.map((run) => (
                                <li key={run.id}>
                                    <Button onClick={() => setRunId(run.id)}>
                                        {run.request.scan
                                            ? 'Scan'
                                            : run.request.downloadId
                                              ? 'Import'
                                              : 'Apply preview'}{' '}
                                        · {label(run.status)} · {date(run.createdAtUtc)}
                                    </Button>
                                </li>
                            ))}
                        </ul>
                    </>
                ))}
            {duplicates.data && view === 'duplicates' && !group && (
                <ul>
                    {duplicates.data.items.map((row) => (
                        <li key={row.platformId + '/' + row.sha1}>
                            <Button
                                onClick={() => {
                                    setGroup(row);
                                    setPage(1);
                                }}
                            >
                                {row.files} copies · {row.example.gameTitle}
                            </Button>
                            <small className="mono break-all">{row.sha1}</small>
                        </li>
                    ))}
                </ul>
            )}
            {files.data && (view === 'conflicts' || group) && (
                <AuditFiles files={files.data.items} link onClick={onClose} />
            )}
            {result.data && result.data.total > limit && (
                <Pager page={page} total={result.data.total} pageSize={limit} onChange={setPage} />
            )}
        </Modal>
    );
}

export function GameAudit({ gameId }: { gameId: number }) {
    const report = useResource<GameAuditReport>('library/games/' + gameId + '/audit');
    return (
        <>
            <ErrorBox error={report.error} retry={report.reload} />
            {report.loading && !report.data && <Loading />}
            {report.data && (
                <div>
                    <p className="muted">Based on the latest file checks recorded in the library.</p>
                    <Badge value={report.data.availability} />
                    {report.data.missingDiscs.length > 0 && (
                        <p className="danger-text">
                            Missing or incomplete discs {report.data.missingDiscs.join(', ')}
                        </p>
                    )}
                    {report.data.sets.length > 0 && (
                        <div className="table-wrap">
                            <table>
                                <thead>
                                    <tr>
                                        <th>Set</th>
                                        <th>Status</th>
                                        <th>DAT-verified files</th>
                                    </tr>
                                </thead>
                                <tbody>
                                    {report.data.sets.map((set) => (
                                        <tr key={set.groupId}>
                                            <td>
                                                {set.discNumber ? 'Disc ' + set.discNumber : 'File set'}
                                                <AuditFiles files={set.problems} />
                                            </td>
                                            <td>
                                                <Badge value={set.availability} />
                                            </td>
                                            <td>
                                                {set.verifiedFiles} / {set.files}
                                            </td>
                                        </tr>
                                    ))}
                                </tbody>
                            </table>
                        </div>
                    )}
                    <h3>DAT coverage</h3>
                    {report.data.catalogs.length === 0 && <p>No matching DAT release found.</p>}
                    {report.data.catalogs.map((catalog, index) => (
                        <details key={index}>
                            <summary>
                                {catalog.release} · {catalog.catalog}
                            </summary>
                            <p>
                                {catalog.matched} matched · {catalog.missing.length} missing
                            </p>
                            <ul>
                                {catalog.missing.map((entry, item) => (
                                    <li key={item}>{entry}</li>
                                ))}
                            </ul>
                        </details>
                    ))}
                </div>
            )}
        </>
    );
}

function AuditFiles({ files, link, onClick }: { files: AuditFile[]; link?: boolean; onClick?: () => void }) {
    if (!files.length) return null;
    return (
        <ul>
            {files.map((file) => (
                <li key={file.gameId + '/' + file.path}>
                    {link && (
                        <Link to={'/games/' + file.gameId} onClick={onClick}>
                            {file.gameTitle}
                        </Link>
                    )}
                    <small className="break-all">
                        {file.path}
                        {file.issue ? ' · ' + label(file.issue) : ''}
                    </small>
                </li>
            ))}
        </ul>
    );
}

function pageRoute(route: string, page: number) {
    return route + '?offset=' + (page - 1) * limit + '&limit=' + limit;
}
