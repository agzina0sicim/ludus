import { useState, type ReactNode } from 'react';
import { Plus, Pencil, Trash2, PlugZap, LayoutGrid, List } from 'lucide-react';
import { SettingsActions } from './SettingsToolbar';
import { api } from './api';
import { useResource } from './hooks';
import { useLabel, useLocale } from './i18n';
import { Action, Badge, Button, Confirm, Empty, ErrorBox, Field, Loading, Modal, useToast } from './ui';
import type { Row } from './types';

export type Values = Record<string, unknown>;
export type FormField = {
    key: string;
    label: [string, string];
    type?:
        | 'number'
        | 'nullableNumber'
        | 'boolean'
        | 'secret'
        | 'select'
        | 'list'
        | 'numbers'
        | 'textarea'
        | 'color'
        | 'url';
    options?: string[];
    required?: boolean;
    min?: number;
    max?: number;
    maxLength?: number;
    pattern?: string;
    hint?: [string, string];
    readOnly?: boolean;
};
export function payload(fields: FormField[], values: Values): Values {
    return Object.fromEntries(
        fields.map((field) => {
            const value = values[field.key];
            if (field.type === 'secret')
                return [field.key, value === undefined || value === null ? null : String(value)];
            if (field.type === 'nullableNumber')
                return [field.key, value === '' || value == null ? null : Number(value)];
            if (field.type === 'number') return [field.key, Number(value)];
            if (field.type === 'list' || field.type === 'numbers') {
                const list = Array.isArray(value)
                    ? value
                    : String(value ?? '')
                          .split(/[\n,]+/)
                          .map((item) => item.trim())
                          .filter(Boolean);
                return [field.key, field.type === 'numbers' ? list.map(Number) : list];
            }
            if (field.type === 'boolean') return [field.key, Boolean(value)];
            return [field.key, value ?? ''];
        }),
    );
}
export function Fields({
    fields,
    values,
    onChange,
    compact = false,
}: {
    fields: FormField[];
    values: Values;
    onChange: (values: Values) => void;
    compact?: boolean;
}) {
    const { t } = useLocale();
    const label = useLabel();
    return (
        <div className="form-grid">
            {fields.map((field) => {
                const value = values[field.key];
                const update = (next: unknown) => onChange({ ...values, [field.key]: next });
                if (field.type === 'boolean' && compact)
                    return (
                        <Field
                            key={field.key}
                            label={t(...field.label)}
                            hint={field.hint && t(...field.hint)}
                        >
                            <input
                                type="checkbox"
                                checked={Boolean(value)}
                                onChange={(event) => update(event.target.checked)}
                            />
                        </Field>
                    );
                if (field.type === 'boolean')
                    return (
                        <label className="check field-check" key={field.key}>
                            <input
                                type="checkbox"
                                checked={Boolean(value)}
                                onChange={(event) => update(event.target.checked)}
                            />
                            <span>
                                {t(...field.label)}
                                {field.hint && <small>{t(...field.hint)}</small>}
                            </span>
                        </label>
                    );
                if (field.type === 'secret')
                    return (
                        <SecretField
                            key={field.key}
                            field={field}
                            value={value}
                            configured={Boolean(values[field.key + 'Configured'])}
                            compact={compact}
                            update={update}
                        />
                    );
                const string = Array.isArray(value) ? value.join(', ') : String(value ?? '');
                return (
                    <Field key={field.key} label={t(...field.label)} hint={field.hint && t(...field.hint)}>
                        {field.type === 'select' ? (
                            <select
                                value={string}
                                required={field.required}
                                onChange={(event) => update(event.target.value)}
                            >
                                {field.options?.map((option) => (
                                    <option key={option} value={option}>
                                        {label(option)}
                                    </option>
                                ))}
                            </select>
                        ) : field.type === 'textarea' ? (
                            <textarea
                                value={string}
                                required={field.required}
                                maxLength={field.maxLength ?? 4096}
                                onChange={(event) => update(event.target.value)}
                            />
                        ) : (
                            <input
                                type={
                                    field.type === 'number' || field.type === 'nullableNumber'
                                        ? 'number'
                                        : field.type === 'color'
                                          ? 'color'
                                          : field.type === 'url'
                                            ? 'url'
                                            : 'text'
                                }
                                value={string}
                                required={field.required}
                                min={field.min}
                                max={field.max}
                                maxLength={field.maxLength ?? 4096}
                                pattern={field.pattern}
                                readOnly={field.readOnly}
                                step={1}
                                onChange={(event) => update(event.target.value)}
                            />
                        )}
                    </Field>
                );
            })}
        </div>
    );
}
function SecretField({
    field,
    value,
    configured,
    compact,
    update,
}: {
    field: FormField;
    value: unknown;
    configured: boolean;
    compact: boolean;
    update: (next: unknown) => void;
}) {
    const { t } = useLocale();
    const [mode, setMode] = useState(configured ? 'keep' : 'replace');
    return (
        <Field
            label={t(...field.label)}
            hint={
                field.hint
                    ? t(...field.hint)
                    : compact
                      ? undefined
                      : configured
                        ? t('Verschlüsselt gespeichert', 'Stored encrypted')
                        : t('Noch nicht hinterlegt', 'Not configured')
            }
        >
            {(!compact || configured) && (
                <select
                    aria-label={`${t(...field.label)}: ${t('Aktion', 'action')}`}
                    value={mode}
                    onChange={(event) => {
                        setMode(event.target.value);
                        update(event.target.value === 'keep' ? null : '');
                    }}
                >
                    <option value="keep">{t('Unverändert lassen', 'Keep unchanged')}</option>
                    <option value="replace">{t('Neuen Wert setzen', 'Set new value')}</option>
                    <option value="clear">{t('Gespeicherten Wert löschen', 'Clear stored value')}</option>
                </select>
            )}
            {mode === 'replace' && (
                <input
                    aria-label={t(...field.label)}
                    type="password"
                    autoComplete="new-password"
                    value={String(value ?? '')}
                    maxLength={4096}
                    required={field.required || configured}
                    onChange={(event) => update(event.target.value)}
                />
            )}
        </Field>
    );
}
export function Editor({
    title,
    initial,
    fields,
    onSave,
    onClose,
    children,
    compact = false,
    serialize,
    onTest,
}: {
    title: string;
    initial: Values;
    fields: FormField[];
    onSave: (values: Values) => Promise<unknown>;
    onClose: () => void;
    children?: (values: Values, setValues: (next: Values) => void) => ReactNode;
    compact?: boolean;
    serialize?: (values: Values) => Values;
    onTest?: (values: Values) => Promise<unknown>;
}) {
    const { t } = useLocale();
    const [values, setValues] = useState(initial);
    const [operation, setOperation] = useState<'save' | 'test'>();
    const [error, setError] = useState<unknown>();
    const [testPassed, setTestPassed] = useState(false);
    const busy = operation !== undefined;
    const request = () => (serialize ? serialize(values) : children ? values : payload(fields, values));
    return (
        <Modal
            title={title}
            onClose={onClose}
            busy={busy}
            wide={!compact}
            className={compact ? 'compact-editor' : undefined}
        >
            <form
                onSubmit={async (event) => {
                    event.preventDefault();
                    if (busy) return;
                    setOperation('save');
                    setError(undefined);
                    try {
                        await onSave(request());
                        onClose();
                    } catch (err) {
                        setError(err);
                    } finally {
                        setOperation(undefined);
                    }
                }}
            >
                <fieldset disabled={busy} className={compact ? 'settings-form' : undefined}>
                    <Fields
                        fields={fields}
                        values={values}
                        compact={compact}
                        onChange={(next) => {
                            setTestPassed(false);
                            setValues(next);
                        }}
                    />
                    {children?.(values, setValues)}
                </fieldset>
                <footer className="editor-footer">
                    <ErrorBox error={error} />
                    {testPassed && (
                        <p className="editor-test-status" role="status">
                            {t('Verbindung erfolgreich getestet.', 'Connection test succeeded.')}
                        </p>
                    )}
                    <div className="dialog-actions">
                        {onTest && (
                            <Button
                                disabled={busy}
                                busy={operation === 'test'}
                                onClick={async (event) => {
                                    if (busy || !event.currentTarget.form?.reportValidity()) return;
                                    setOperation('test');
                                    setError(undefined);
                                    setTestPassed(false);
                                    try {
                                        await onTest(request());
                                        setTestPassed(true);
                                    } catch (err) {
                                        setError(err);
                                    } finally {
                                        setOperation(undefined);
                                    }
                                }}
                            >
                                {t('Testen', 'Test')}
                            </Button>
                        )}
                        <Button disabled={busy} onClick={onClose}>
                            {t('Abbrechen', 'Cancel')}
                        </Button>
                        <Button type="submit" variant="primary" disabled={busy} busy={operation === 'save'}>
                            {t('Speichern', 'Save')}
                        </Button>
                    </div>
                </footer>
            </form>
        </Modal>
    );
}
export function CrudSection({
    title,
    endpoint,
    fields,
    defaults,
    columns,
    testEndpoint,
    extra,
    cards = false,
    allowCreate = true,
    idKey = 'id',
    renderEditor,
    canEdit,
}: {
    title: string;
    endpoint: string;
    fields: FormField[];
    defaults: Values;
    columns: { key: string; label: string }[];
    testEndpoint?: (row: Row) => string;
    extra?: (row: Row) => ReactNode;
    allowCreate?: boolean;
    cards?: boolean;
    idKey?: string;
    renderEditor?: (props: {
        initial: Values;
        onClose: () => void;
        onSave: (values: Values) => Promise<unknown>;
    }) => ReactNode;
    canEdit?: (row: Row) => boolean;
}) {
    const { t } = useLocale();
    const label = useLabel();
    const toast = useToast();
    const data = useResource<Row[]>(endpoint);
    const [edit, setEdit] = useState<Values>();
    const [remove, setRemove] = useState<Row>();
    const [tableView, setTableView] = useState(false);
    const showCards = cards && !tableView;
    const editorProps = edit && {
        initial: edit,
        onClose: () => setEdit(undefined),
        onSave: async (values: Values) => {
            const existing = edit[idKey] !== undefined;
            await api(existing ? `${endpoint}/${edit[idKey]}` : endpoint, {
                method: existing ? 'PUT' : 'POST',
                body: values,
            });
            toast(t('Gespeichert.', 'Saved.'));
        },
    };
    const rowActions = (row: Row) => (
        <div className="actions">
            {extra?.(row)}
            {testEndpoint && (
                <Action
                    run={async () => {
                        await api(testEndpoint(row), { method: 'POST' });
                        toast(t('Verbindung erfolgreich getestet.', 'Connection test succeeded.'));
                    }}
                >
                    <PlugZap size={17} />
                    {t('Testen', 'Test')}
                </Action>
            )}
            {canEdit?.(row) !== false && (
                <Button
                    className="icon-button"
                    aria-label={`${t('Bearbeiten', 'Edit')}: ${String(row.name ?? row.provider ?? row.host ?? row.id)}`}
                    onClick={() => setEdit({ ...row })}
                >
                    <Pencil size={17} />
                </Button>
            )}
            {allowCreate && canEdit?.(row) !== false && (
                <Button
                    className="icon-button"
                    aria-label={`${t('Entfernen', 'Remove')}: ${String(row.name ?? row.host ?? row.id)}`}
                    onClick={() => setRemove(row)}
                >
                    <Trash2 size={17} />
                </Button>
            )}
        </div>
    );
    const cellValue = (value: unknown) =>
        typeof value === 'boolean' ? (
            <Badge tone={value ? 'good' : ''}>
                {value ? t('Aktiv', 'Enabled') : t('Inaktiv', 'Disabled')}
            </Badge>
        ) : Array.isArray(value) ? (
            (value as unknown[]).join(', ')
        ) : (
            label(String(value ?? '—'))
        );
    return (
        <section className="settings-section">
            {cards && (
                <SettingsActions>
                    <Button aria-pressed={tableView} onClick={() => setTableView(!tableView)}>
                        {tableView ? <LayoutGrid /> : <List />}
                        {tableView ? t('Karten', 'Cards') : t('Verwalten', 'Manage')}
                    </Button>
                </SettingsActions>
            )}
            <div className="section-heading">
                <div>
                    <h2>{title}</h2>
                </div>
                {allowCreate && !showCards && (
                    <Button onClick={() => setEdit({ ...defaults })}>
                        <Plus size={17} />
                        {t('Hinzufügen', 'Add')}
                    </Button>
                )}
            </div>
            <ErrorBox error={data.error} retry={data.reload} />
            {data.loading && !data.data ? (
                <Loading />
            ) : showCards && data.data ? (
                <div className="provider-grid">
                    {data.data.map((row) => (
                        <article className="provider-card" key={String(row[idKey])}>
                            <h3>{cellValue(row[columns[0].key])}</h3>
                            <dl>
                                {columns.slice(1).map((column) => (
                                    <div key={column.key}>
                                        <dt>{column.label}</dt>
                                        <dd>{cellValue(row[column.key])}</dd>
                                    </div>
                                ))}
                            </dl>
                            {rowActions(row)}
                        </article>
                    ))}
                    {allowCreate && (
                        <button
                            className="provider-add"
                            aria-label={t('Hinzufügen', 'Add')}
                            title={t('Hinzufügen', 'Add')}
                            onClick={() => setEdit({ ...defaults })}
                        >
                            <Plus />
                        </button>
                    )}
                </div>
            ) : data.data?.length === 0 ? (
                <Empty title={t('Noch keine Einträge', 'No entries yet')} />
            ) : (
                <div className="table-wrap">
                    <table>
                        <thead>
                            <tr>
                                {columns.map((column) => (
                                    <th key={column.key}>{column.label}</th>
                                ))}
                                <th>{t('Aktionen', 'Actions')}</th>
                            </tr>
                        </thead>
                        <tbody>
                            {data.data?.map((row) => (
                                <tr key={String(row[idKey])}>
                                    {columns.map((column) => (
                                        <td key={column.key}>{cellValue(row[column.key])}</td>
                                    ))}
                                    <td>{rowActions(row)}</td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {editorProps &&
                (renderEditor ? (
                    renderEditor(editorProps)
                ) : (
                    <Editor title={title} fields={fields} {...editorProps} />
                ))}
            {remove && (
                <Confirm
                    title={t('Eintrag entfernen?', 'Remove entry?')}
                    text={t(
                        'Verknüpfte Einträge können das Entfernen verhindern.',
                        'Linked records may prevent removal.',
                    )}
                    onClose={() => setRemove(undefined)}
                    onConfirm={() => api(`${endpoint}/${remove[idKey]}`, { method: 'DELETE' })}
                />
            )}
        </section>
    );
}
