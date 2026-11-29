import { useState } from 'react';
import { api } from '../api';
import { Editor } from '../forms';
import { useResource } from '../hooks';
import { date, useLabel, useLocale } from '../i18n';
import { field } from '../settings-schema';
import { Action, Button, ErrorBox, useToast } from '../ui';

type ProwlarrState = {
    baseUrl: string;
    apiKeyConfigured: boolean;
    enabled: boolean;
    pending: boolean;
    status: string | null;
    finishedAtUtc: string | null;
    errorCode: string | null;
};

const fields = [
    field('baseUrl', 'Prowlarr-URL', 'Prowlarr URL', {
        type: 'url',
        required: true,
        maxLength: 2048,
        hint: [
            'Serveradresse mit optionalem URL-Pfad. Beispiel: http://prowlarr:9696',
            'Server address with optional URL base. Example: http://prowlarr:9696',
        ],
    }),
    field('apiKey', 'Prowlarr-API-Key', 'Prowlarr API key', { type: 'secret' }),
    field('enabled', 'Alle 15 Minuten automatisch abgleichen', 'Sync automatically every 15 minutes', {
        type: 'boolean',
    }),
];

export function ProwlarrSettings() {
    const { t, locale } = useLocale();
    const label = useLabel();
    const toast = useToast();
    const connection = useResource<ProwlarrState>('settings/prowlarr', 30000);
    const settings = connection.data;
    const [editing, setEditing] = useState(false);
    const running = settings?.pending || settings?.status === 'Running';
    return (
        <section className="settings-section">
            <div className="section-heading">
                <h2>Prowlarr</h2>
                {settings && (
                    <div className="actions">
                        <Button onClick={() => setEditing(true)}>{t('Konfigurieren', 'Configure')}</Button>
                        <Action
                            disabled={!settings.apiKeyConfigured || running}
                            run={async () => {
                                await api('settings/prowlarr/sync', { method: 'POST' });
                                connection.reload();
                                toast(t('Prowlarr-Abgleich eingeplant.', 'Prowlarr sync queued.'));
                            }}
                        >
                            {t('Jetzt abgleichen', 'Sync now')}
                        </Action>
                    </div>
                )}
            </div>
            <ErrorBox error={connection.error} retry={connection.reload} />
            {settings && (
                <p className="muted" role="status">
                    {!settings.apiKeyConfigured
                        ? t(
                              'URL und API-Key hinterlegen, um Indexer aus Prowlarr zu übernehmen.',
                              'Enter a URL and API key to import indexers from Prowlarr.',
                          )
                        : running
                          ? t('Abgleich eingeplant oder in Arbeit.', 'Sync queued or in progress.')
                          : settings.finishedAtUtc && settings.status
                            ? `${t('Letzter Abgleich', 'Last sync')} · ${date(settings.finishedAtUtc, locale)} · ${label(settings.status)}${settings.errorCode ? ` (${settings.errorCode})` : ''}`
                            : t('Noch kein Abgleich durchgeführt.', 'No sync has run yet.')}
                </p>
            )}
            {settings && editing && (
                <Editor
                    title={t('Prowlarr-Abgleich', 'Prowlarr sync')}
                    initial={{ ...settings, enabled: settings.baseUrl ? settings.enabled : true }}
                    fields={fields}
                    onClose={() => setEditing(false)}
                    onSave={async (body) => {
                        await api('settings/prowlarr', { method: 'PUT', body });
                        connection.reload();
                        toast(t('Prowlarr-Einstellungen gespeichert.', 'Prowlarr settings saved.'));
                    }}
                />
            )}
        </section>
    );
}
