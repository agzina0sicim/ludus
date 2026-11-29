import { useState } from 'react';
import { ApiError, api } from '../api';
import { Editor, payload, type Values } from '../forms';
import { useLabel, useLocale } from '../i18n';
import { clientFields, clientKinds, qBittorrentFields } from '../settings-schema';
import { Button, Modal } from '../ui';

export function DownloadClientEditor({
    initial,
    onClose,
    onSave,
}: {
    initial: Values;
    onClose: () => void;
    onSave: (values: Values) => Promise<unknown>;
}) {
    const { t } = useLocale();
    const label = useLabel();
    const existing = initial.id !== undefined;
    const [kind, setKind] = useState(existing ? String(initial.kind) : '');
    const title = existing
        ? t('Download-Client bearbeiten', 'Edit download client')
        : t('Download-Client hinzufügen', 'Add download client');

    if (!kind) {
        return (
            <Modal title={title} onClose={onClose}>
                <div className="client-kind-options">
                    {clientKinds.map((option) => (
                        <Button key={option} onClick={() => setKind(option)}>
                            {label(option)}
                        </Button>
                    ))}
                </div>
            </Modal>
        );
    }

    const values = { ...initial, kind, name: existing ? initial.name : label(kind) };
    if (kind !== 'QBittorrent') {
        return (
            <Editor
                title={`${title} · ${label(kind)}`}
                fields={clientFields}
                initial={values}
                onSave={onSave}
                onClose={onClose}
            />
        );
    }

    return (
        <Editor
            title={`${title} · ${label(kind)}`}
            initial={{ ...values, ...qBittorrentValues(initial, existing) }}
            fields={qBittorrentFields}
            onSave={onSave}
            onClose={onClose}
            compact
            serialize={(form) => {
                const baseUrl = qBittorrentUrl(form);
                if (!baseUrl) throw new ApiError(400, 'InvalidClientAddress');
                const { host, port, useSsl, urlBase, category, initialState, ...body } = payload(
                    qBittorrentFields,
                    form,
                );
                return {
                    ...body,
                    kind,
                    baseUrl,
                    qBittorrentStartPaused:
                        initialState === 'ClientDefault' ? null : initialState === 'Paused',
                };
            }}
            onTest={(configuration) =>
                api('download-clients/test', { method: 'POST', body: { configuration, id: initial.id } })
            }
        />
    );
}

function qBittorrentValues(initial: Values, existing: boolean): Values {
    const url = new URL(String(initial.baseUrl || 'http://localhost:8080'));
    const useSsl = url.protocol === 'https:';
    return {
        host: url.hostname,
        port: url.port || (useSsl ? 443 : 80),
        useSsl,
        urlBase: url.pathname === '/' ? '' : url.pathname,
        category: 'ludus',
        initialState:
            initial.qBittorrentStartPaused === true
                ? 'Paused'
                : existing && initial.qBittorrentStartPaused == null
                  ? 'ClientDefault'
                  : 'Started',
    };
}

function qBittorrentUrl(form: Values): string | undefined {
    const host = String(form.host).trim();
    const path = String(form.urlBase).trim();
    if (!host || /[\s/%?@#\\]/u.test(host) || /[?@#\\]/u.test(path)) return;
    const hostname = host.includes(':') && !host.startsWith('[') ? `[${host}]` : host;
    const scheme = form.useSsl ? 'https' : 'http';
    const url = URL.parse(`${scheme}://${hostname}:${form.port}`);
    if (!url) return;
    url.pathname = path;
    return url.href.replace(/\/$/, '');
}
