import { useEffect, useState } from 'react';
import { api } from '../api';
import { label } from '../display';
import { useResource } from '../hooks';
import { Badge, Button, ErrorBox, Pager } from '../ui';

type RunItem = {
    rootId?: number;
    path: string;
    outcome: string;
    code: string;
    target?: string;
    verification?: string;
};

export type LibraryRun = {
    id: string;
    status: string;
    request: { previewId?: string; scan?: object; downloadId?: number };
    createdAtUtc: string;
    files: number;
    added: number;
    relocated: number;
    missing: number;
    skipped: number;
    itemCount: number;
    latestItem?: RunItem;
    errorCode?: string;
};

export async function startLibraryRun(request: object) {
    return api<LibraryRun>('system/library/runs', { method: 'POST', body: request });
}

export function LibraryRunPanel({
    id,
    onRun,
    onReset,
    onClose,
}: {
    id: string;
    onRun: (id: string) => void;
    onReset: () => void;
    onClose: () => void;
}) {
    const [live, setLive] = useState<LibraryRun>();
    const [page, setPage] = useState(1);
    const [error, setError] = useState<unknown>();
    const [busy, setBusy] = useState(false);
    const [pollMs, setPollMs] = useState(2000);
    const resource = useResource<LibraryRun>('system/library/runs/' + id, pollMs);
    useEffect(() => {
        const receive = (event: Event) => {
            const detail = (event as CustomEvent<LibraryRun>).detail;
            if (detail.id === id) setLive(detail);
        };
        window.addEventListener('ludus:library-run', receive);
        return () => window.removeEventListener('ludus:library-run', receive);
    }, [id]);
    const snapshot = resource.data;
    const run = snapshot && !isRunning(snapshot) ? snapshot : live?.id === id ? live : snapshot;
    const running = run ? isRunning(run) : true;
    useEffect(() => {
        if (!running || resource.error) setPollMs(0);
    }, [running, resource.error]);
    const pageSize = 25;
    const items = useResource<RunItem[]>(
        run && !running && run.itemCount
            ? 'system/library/runs/' + id + '/items?offset=' + (page - 1) * pageSize + '&limit=' + pageSize
            : null,
    );
    const submit = async (action: () => Promise<void>) => {
        setBusy(true);
        setError(undefined);
        try {
            await action();
        } catch (reason) {
            setError(reason);
        } finally {
            setBusy(false);
        }
    };
    return (
        <div>
            <div aria-live="polite">
                <Badge value={run?.status === 'PreviewReady' ? 'Preview ready' : run?.status || 'Queued'} />
                {running && run?.latestItem && (
                    <p>
                        {run.itemCount} entries · {run.latestItem.path} · {describe(run.latestItem.code)}
                    </p>
                )}
                {run && !running && (
                    <p>
                        {run.files} files · {run.added} added · {run.relocated} relocated · {run.missing}{' '}
                        missing · {run.skipped} skipped
                    </p>
                )}
                {run?.errorCode && (
                    <p role="alert" className="danger-text">
                        {describe(run.errorCode)}
                    </p>
                )}
            </div>
            <ErrorBox error={error || resource.error || items.error} />
            {items.data && items.data.length > 0 && (
                <div className="table-wrap">
                    <table>
                        <thead>
                            <tr>
                                <th>Path</th>
                                <th>Action</th>
                                <th>Reason</th>
                            </tr>
                        </thead>
                        <tbody>
                            {items.data.map((item, index) => (
                                <tr key={index}>
                                    <td>
                                        {item.path}
                                        {item.rootId && <small>Root #{item.rootId}</small>}
                                        {item.target && <small>{item.target}</small>}
                                    </td>
                                    <td>{describe(item.outcome)}</td>
                                    <td>
                                        {describe(item.code)}
                                        {item.verification && <small>{label(item.verification)}</small>}
                                    </td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                    {run && run.itemCount > pageSize && (
                        <Pager page={page} total={run.itemCount} pageSize={pageSize} onChange={setPage} />
                    )}
                </div>
            )}
            <div className="dialog-actions">
                <Button onClick={onClose}>Close</Button>
                {running && run && !run.request.previewId && (
                    <Button
                        disabled={busy}
                        onClick={() =>
                            void submit(async () => {
                                await api('system/library/runs/' + id, { method: 'DELETE' });
                                resource.reload();
                            })
                        }
                    >
                        Cancel preview
                    </Button>
                )}
                {(!running || Boolean(resource.error)) && (
                    <Button disabled={busy} onClick={onReset}>
                        New preview
                    </Button>
                )}
                {run?.status === 'PreviewReady' && (
                    <Button
                        variant="primary"
                        busy={busy}
                        onClick={() =>
                            void submit(async () => {
                                onRun((await startLibraryRun({ previewId: id })).id);
                            })
                        }
                    >
                        Apply changes
                    </Button>
                )}
            </div>
        </div>
    );
}

function isRunning(run: LibraryRun) {
    return run.status === 'Queued' || run.status === 'Running';
}

function describe(code: string) {
    if (code === 'LibraryPlanChanged')
        return 'The files or library changed since this preview. Create a new preview to continue.';
    if (code === 'AmbiguousDiscReplacement')
        return 'The release does not identify which discs it would replace.';
    return code.replace(/([a-z0-9])([A-Z])/g, '$1 $2');
}
