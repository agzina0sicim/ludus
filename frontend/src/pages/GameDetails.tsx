import { useEffect, useState, type CSSProperties } from 'react';
import {
    AlertCircle,
    ClipboardCheck,
    Download,
    FolderOpen,
    History,
    Link2,
    Pencil,
    RefreshCw,
    Search,
    Trash2,
} from 'lucide-react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { api, mediaUrl, query } from '../api';
import { useResource } from '../hooks';
import { bytes, date, label } from '../display';
import {
    Action,
    Badge,
    Button,
    Confirm,
    Cover,
    Empty,
    ErrorBox,
    Field,
    Loading,
    Modal,
    useToast,
} from '../ui';
import type {
    GameDetails,
    GameFile,
    MediaLink,
    Platform,
    Profile,
    RootFolder,
    SearchResults,
} from '../types';
import { HistoryTable } from './Activity';
import { GameAudit } from './LibraryAudit';

export default function GameDetailsPage() {
    const { id } = useParams();

    const navigate = useNavigate();
    const [tab, setTab] = useState('files');
    const [metadataLanguage, setMetadataLanguage] = useState<string>();
    const data = useResource<GameDetails>(
        /^\d+$/.test(id ?? '')
            ? `games/${id}${metadataLanguage ? `?${query({ language: metadataLanguage })}` : ''}`
            : null,
        60000,
    );
    const platforms = useResource<Platform[]>('platforms');
    const profiles = useResource<Profile[]>('profiles');
    const [edit, setEdit] = useState(false);
    const [remove, setRemove] = useState(false);
    const [attach, setAttach] = useState(false);
    useEffect(() => {
        setTab('files');
        setEdit(false);
        setRemove(false);
        setAttach(false);
    }, [id]);
    const game = data.data;
    const toast = useToast();
    if (!/^\d+$/.test(id ?? '')) return <Empty title="Invalid game" />;
    if (!game)
        return (
            <>
                <ErrorBox error={data.error} retry={data.reload} />
                {data.loading && <Loading />}
            </>
        );
    const platform = platforms.data?.find((item) => item.id === game.platformId);
    const profile = profiles.data?.find((item) => item.profile.id === game.qualityProfileId)?.profile;
    const baseFiles = game.files.filter((file) => file.contentKind === 'Base' && !file.missing);
    const score = baseFiles.length ? Math.max(...baseFiles.map((file) => file.score)) : undefined;
    const accent = platform?.accentColor;
    return (
        <section className="game-page compact-page">
            <div className="view-toolbar game-tools" role="group" aria-label="Game actions">
                <div className="actions">
                    {(
                        [
                            ['files', 'Files', FolderOpen],
                            ['audit', 'Audit', ClipboardCheck],
                            ['search', 'Interactive search', Search],
                            ['history', 'Game history', History],
                        ] as const
                    ).map(([value, text, Icon]) => (
                        <Button key={value} aria-pressed={tab === value} onClick={() => setTab(value)}>
                            <Icon size={16} />
                            {text}
                        </Button>
                    ))}
                </div>
                <div className="actions">
                    <Button popoverTarget="game-metadata">
                        <Link2 size={16} />
                        Metadata
                    </Button>
                    <Button onClick={() => setEdit(true)}>
                        <Pencil size={16} />
                        Edit
                    </Button>
                    <Button aria-label="Remove game" title="Remove game" onClick={() => setRemove(true)}>
                        <Trash2 size={16} />
                        Remove
                    </Button>
                </div>
            </div>
            <div id="game-metadata" popover="auto" className="game-metadata-menu">
                <Button
                    popoverTarget="game-metadata"
                    popoverTargetAction="hide"
                    onClick={() => setAttach(true)}
                >
                    Link metadata
                </Button>
                <Action
                    disabled={!game.metadataReferences.length}
                    run={async () => {
                        await api(`games/${id}/refresh-metadata`, { method: 'POST' });
                        toast('Metadata refreshed.');
                    }}
                >
                    <RefreshCw size={16} />
                    Refresh
                </Action>
            </div>
            <ErrorBox error={data.error} retry={data.reload} />
            <header
                className="game-banner"
                style={
                    accent && /^#[0-9a-f]{6}$/i.test(accent)
                        ? ({ '--game-accent': accent } as CSSProperties)
                        : undefined
                }
            >
                <Cover path={game.coverRelativePath} title={game.title} accent={accent} />
                <div className="game-identity">
                    <Link to="/">Library</Link>
                    <h1>{game.title}</h1>
                    {game.availableMetadataLanguages.length > 0 && (
                        <Field label="Metadata version">
                            <select
                                value={metadataLanguage ?? game.requestedMetadataLanguage}
                                onChange={(event) => setMetadataLanguage(event.target.value)}
                            >
                                {game.availableMetadataLanguages.map((language) => (
                                    <option key={language} value={language}>
                                        {language.toUpperCase()}
                                    </option>
                                ))}
                            </select>
                        </Field>
                    )}
                    <p>
                        {[
                            platform?.name,
                            game.releaseDateUtc && game.releaseDatePrecision === 'Exact'
                                ? date(game.releaseDateUtc, 'short')
                                : game.releaseYear,
                            ...game.genres,
                        ]
                            .filter(Boolean)
                            .join(' · ')}
                    </p>
                    <div className="actions">
                        <Badge value={game.status} />
                        <Badge>{game.monitored ? 'Monitored' : 'Unmonitored'}</Badge>
                    </div>
                    <dl className="game-facts">
                        {game.developer && (
                            <div>
                                <dt>Developer</dt>
                                <dd>{game.developer}</dd>
                            </div>
                        )}
                        {game.publisher && (
                            <div>
                                <dt>Publisher</dt>
                                <dd>{game.publisher}</dd>
                            </div>
                        )}
                        {profile && (
                            <div>
                                <dt>Profile / cutoff</dt>
                                <dd>
                                    {profile.name} · {score ?? '—'} / {profile.upgradeUntilScore}
                                </dd>
                            </div>
                        )}
                        {(game.serials.length > 0 || game.baseTitleId) && (
                            <div>
                                <dt>Game identifiers</dt>
                                <dd className="mono">
                                    {[...game.serials, game.baseTitleId].filter(Boolean).join(' · ')}
                                </dd>
                            </div>
                        )}
                    </dl>
                </div>
            </header>
            <div className="detail-body">
                {game.description && (
                    <section className="game-overview">
                        <h2>Overview</h2>
                        <p className="hint">
                            Title: {(game.titleLanguage ?? 'unknown').toUpperCase()} · Description:{' '}
                            {(game.descriptionLanguage ?? 'unknown').toUpperCase()}
                        </p>
                        <p>{game.description}</p>
                    </section>
                )}
                <section key={game.id}>
                    <h2>
                        {tab === 'history'
                            ? 'Game history'
                            : tab === 'search'
                              ? 'Interactive search'
                              : tab === 'audit'
                                ? 'Audit'
                                : 'Files & verification'}
                    </h2>
                    {tab === 'history' ? (
                        <HistoryTable gameId={game.id} />
                    ) : tab === 'search' ? (
                        <InteractiveSearch gameId={game.id} />
                    ) : tab === 'audit' ? (
                        <GameAudit gameId={game.id} />
                    ) : !game.files.length ? (
                        <Empty
                            title="No ROM yet"
                            text="Run an interactive search or scan your existing library."
                        >
                            <Button onClick={() => setTab('search')}>
                                <Search size={18} />
                                Search releases
                            </Button>
                        </Empty>
                    ) : (
                        <GameFiles files={game.files} />
                    )}
                </section>
            </div>
            {edit && <EditGame game={game} onClose={() => setEdit(false)} />}
            {attach && <AttachMetadata game={game} onClose={() => setAttach(false)} />}
            {remove && (
                <Confirm
                    title="Remove game?"
                    text="Removes the game and its file records from Ludus. ROM files remain on disk."
                    onClose={() => setRemove(false)}
                    onConfirm={async () => {
                        await api(`games/${id}`, { method: 'DELETE' });
                        navigate('/');
                    }}
                />
            )}
        </section>
    );
}

function GameFiles({ files }: { files: GameFile[] }) {
    const groups = new Map<string, GameFile[]>();
    for (const file of files) {
        const group = groups.get(file.contentKind);
        if (group) group.push(file);
        else groups.set(file.contentKind, [file]);
    }
    return (
        <div className="game-files">
            {[...new Set(['Base', 'Update', 'Dlc', ...groups.keys()])].map((kind) => {
                const items = groups.get(kind);
                return (
                    items && (
                        <details
                            className="file-group"
                            key={kind}
                            open={kind === 'Base' || groups.size === 1}
                        >
                            <summary>
                                {kind === 'Update' ? 'Updates' : label(kind)} <span>({items.length})</span>
                            </summary>
                            {items.map((file) => (
                                <FileRow key={file.id} file={file} />
                            ))}
                        </details>
                    )
                );
            })}
        </div>
    );
}

function FileRow({ file }: { file: GameFile }) {
    return (
        <article className="file-row">
            <div className="file-heading">
                <div>
                    <h3>{file.originalFileName}</h3>
                    <div className="file-meta">
                        <Badge value={file.verificationStatus} />
                        {file.containerIntegrity && (
                            <Badge>Container {file.containerIntegrity.toLowerCase()}</Badge>
                        )}
                        {file.availabilityIssue && <Badge value={file.availabilityIssue} tone="bad" />}
                        {file.contentChangedAtUtc && (
                            <Badge value="Content changed" tone="warm">
                                Content changed · {date(file.contentChangedAtUtc)}
                            </Badge>
                        )}
                        {file.missing && <Badge tone="bad">File missing</Badge>}
                        <span>{bytes(file.size)}</span>
                        {file.regions.length > 0 && <span>{file.regions.join(', ')}</span>}
                    </div>
                </div>
                <Action
                    disabled={file.missing || file.role === 'Directory'}
                    run={async () => {
                        const link = await api<MediaLink>('media/links', {
                            method: 'POST',
                            body: { kind: 'rom', fileId: file.id },
                        });
                        const anchor = document.createElement('a');
                        anchor.href = mediaUrl(link.url);
                        anchor.download = '';
                        anchor.click();
                    }}
                >
                    <Download size={17} />
                    Download
                </Action>
            </div>
            <details>
                <summary>Show checksums</summary>
                <p className="mono break-all">{file.relativePath}</p>
                <div className="file-meta">
                    <Badge value={file.role} />
                    <span>Score {file.score}</span>
                    {file.discNumber != null && (
                        <span>
                            Disc {file.discNumber}
                            {file.discCount ? ' of ' + file.discCount : ''}
                        </span>
                    )}
                    <span>{date(file.importedAtUtc)}</span>
                    {file.languages?.join(', ')}
                </div>
                {file.fileVerificationStatus &&
                    (file.containerIntegrity || file.fileVerificationStatus !== file.verificationStatus) && (
                        <p className="muted">File DAT match · {label(file.fileVerificationStatus)}</p>
                    )}
                <dl className="hashes">
                    {(['crc32', 'md5', 'sha1'] as const).map((key) => (
                        <div key={key}>
                            <dt>{key.toUpperCase()}</dt>
                            <dd className="mono">{file[key] ?? '—'}</dd>
                        </div>
                    ))}
                    {file.contentSha1 && file.contentSha1 !== file.sha1 && (
                        <div>
                            <dt>CONTENT SHA1</dt>
                            <dd className="mono">{file.contentSha1}</dd>
                        </div>
                    )}
                    {file.previousSha1 && (
                        <div>
                            <dt>PREVIOUS SHA1</dt>
                            <dd className="mono">{file.previousSha1}</dd>
                        </div>
                    )}
                </dl>
            </details>
        </article>
    );
}
function EditGame({ game, onClose }: { game: GameDetails; onClose: () => void }) {
    const roots = useResource<RootFolder[]>('root-folders');
    const profiles = useResource<Profile[]>('profiles');
    const [draft, setDraft] = useState({
        title: game.title,
        rootFolderId: game.rootFolderId,
        qualityProfileId: game.qualityProfileId,
        monitored: game.monitored,
    });
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState<unknown>();
    return (
        <Modal title="Edit game" onClose={onClose} busy={busy}>
            <form
                onSubmit={async (event) => {
                    event.preventDefault();
                    setBusy(true);
                    try {
                        await api(`games/${game.id}`, { method: 'PUT', body: draft });
                        onClose();
                    } catch (err) {
                        setError(err);
                    } finally {
                        setBusy(false);
                    }
                }}
            >
                <Field label="Title">
                    <input
                        required
                        maxLength={512}
                        value={draft.title}
                        onChange={(event) => setDraft({ ...draft, title: event.target.value })}
                    />
                </Field>
                <Field
                    label="Root Folder"
                    hint={game.files.length ? 'Root folder is fixed while file records exist.' : undefined}
                >
                    <select
                        value={draft.rootFolderId}
                        disabled={!!game.files.length}
                        onChange={(event) => setDraft({ ...draft, rootFolderId: Number(event.target.value) })}
                    >
                        {roots.data?.map((item) => (
                            <option key={item.id} value={item.id}>
                                {item.name}
                            </option>
                        ))}
                    </select>
                </Field>
                <Field label="Quality profile">
                    <select
                        value={draft.qualityProfileId}
                        onChange={(event) =>
                            setDraft({ ...draft, qualityProfileId: Number(event.target.value) })
                        }
                    >
                        {profiles.data
                            ?.filter((item) => Number(item.profile.platformId) === game.platformId)
                            .map((item) => (
                                <option key={item.profile.id} value={item.profile.id}>
                                    {item.profile.name}
                                </option>
                            ))}
                    </select>
                </Field>
                <label className="check">
                    <input
                        type="checkbox"
                        checked={draft.monitored}
                        onChange={(event) => setDraft({ ...draft, monitored: event.target.checked })}
                    />
                    Monitored
                </label>
                <ErrorBox error={error || roots.error || profiles.error} />
                <div className="dialog-actions">
                    <Button disabled={busy} onClick={onClose}>
                        Cancel
                    </Button>
                    <Button type="submit" variant="primary" busy={busy}>
                        Save
                    </Button>
                </div>
            </form>
        </Modal>
    );
}
function AttachMetadata({ game, onClose }: { game: GameDetails; onClose: () => void }) {
    const [provider, setProvider] = useState(game.metadataReferences[0]?.provider ?? 'Igdb');
    const [externalId, setExternalId] = useState('');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState<unknown>();
    return (
        <Modal title="Link metadata" onClose={onClose} busy={busy}>
            <p className="muted">Enter the provider’s game ID to load its description and cover.</p>
            <form
                onSubmit={async (event) => {
                    event.preventDefault();
                    setBusy(true);
                    try {
                        await api(`games/${game.id}/metadata`, {
                            method: 'PUT',
                            body: { provider, externalId },
                        });
                        onClose();
                    } catch (err) {
                        setError(err);
                    } finally {
                        setBusy(false);
                    }
                }}
            >
                <Field label="Provider">
                    <select value={provider} onChange={(event) => setProvider(event.target.value)}>
                        <option value="Igdb">IGDB</option>
                        <option value="ScreenScraper">ScreenScraper.fr</option>
                    </select>
                </Field>
                <Field label="External game ID">
                    <input
                        required
                        maxLength={128}
                        value={externalId}
                        onChange={(event) => setExternalId(event.target.value)}
                    />
                </Field>
                <ErrorBox error={error} />
                <div className="dialog-actions">
                    <Button disabled={busy} onClick={onClose}>
                        Cancel
                    </Button>
                    <Button type="submit" variant="primary" busy={busy}>
                        Link
                    </Button>
                </div>
            </form>
        </Modal>
    );
}
export function InteractiveSearch({ gameId }: { gameId: number }) {
    const toast = useToast();
    const [data, setData] = useState<SearchResults>();
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState<unknown>();
    return (
        <>
            <div className="section-heading">
                <p className="muted">
                    All releases, including rejected results. Search tickets are valid for 10 minutes.
                </p>
                <Button
                    busy={busy}
                    onClick={async () => {
                        setBusy(true);
                        setError(undefined);
                        setData(undefined);
                        try {
                            setData(await api<SearchResults>(`games/${gameId}/search`));
                        } catch (err) {
                            setError(err);
                        } finally {
                            setBusy(false);
                        }
                    }}
                >
                    <Search size={17} />
                    Search releases
                </Button>
            </div>
            <ErrorBox error={error} />
            {data && data.failures.length > 0 && (
                <div className="notice warning">
                    Some indexers could not be queried:{' '}
                    {data.failures.map((item) => `#${item.indexerId} ${item.code ?? ''}`).join(', ')}
                </div>
            )}
            {data?.truncated && <div className="notice warning">The result set was truncated.</div>}
            {data?.releases.length === 0 && <Empty title="No releases found" />}
            {data && data.releases.length > 0 && (
                <div className="table-wrap">
                    <table>
                        <thead>
                            <tr>
                                <th>Release</th>
                                <th>Score</th>
                                <th>Size</th>
                                <th>Source</th>
                                <th>Decision</th>
                                <th>Action</th>
                            </tr>
                        </thead>
                        <tbody>
                            {data.releases.map((item, index) => (
                                <tr key={`${item.release.indexerId}-${item.release.releaseId}-${index}`}>
                                    <td className="title-cell">
                                        {item.release.title}
                                        <small>
                                            {date(item.release.publishedAtUtc)} ·{' '}
                                            {item.parsed.regions.join(', ')} · {item.parsed.extension}
                                        </small>
                                    </td>
                                    <td>
                                        <strong className="score">{item.decision.score}</strong>
                                        {item.decision.formats.length > 0 && (
                                            <details>
                                                <summary>Formats</summary>
                                                {item.decision.formats.map((format, i) => (
                                                    <p key={i}>
                                                        {format.name}: {format.score > 0 ? '+' : ''}
                                                        {format.score}
                                                    </p>
                                                ))}
                                            </details>
                                        )}
                                    </td>
                                    <td>{bytes(item.release.size)}</td>
                                    <td>
                                        {item.release.protocol}
                                        <small>
                                            #{item.release.indexerId} · {item.release.seeders ?? '—'} Seeders
                                        </small>
                                    </td>
                                    <td>
                                        {item.decision.accepted ? (
                                            <Badge tone="good">Accepted</Badge>
                                        ) : (
                                            <details className="rejections">
                                                <summary
                                                    title={item.decision.rejections
                                                        .map((reason) => reason.messageEn)
                                                        .join('\n')}
                                                >
                                                    <AlertCircle size={19} />
                                                    Rejected ({item.decision.rejections.length})
                                                </summary>
                                                <ul>
                                                    {item.decision.rejections.map((reason, i) => (
                                                        <li key={i}>
                                                            {reason.messageEn}
                                                            {reason.detail && <small>{reason.detail}</small>}
                                                        </li>
                                                    ))}
                                                </ul>
                                            </details>
                                        )}
                                    </td>
                                    <td>
                                        <Action
                                            disabled={!item.decision.accepted || !item.ticket}
                                            run={async () => {
                                                await api(`games/${gameId}/grab`, {
                                                    method: 'POST',
                                                    body: { ticket: item.ticket },
                                                });
                                                toast('Download started.');
                                            }}
                                        >
                                            <Download size={17} />
                                            Grab
                                        </Action>
                                    </td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
        </>
    );
}
