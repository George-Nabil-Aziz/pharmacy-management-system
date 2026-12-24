import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch } from '../../api/client';
import { asText } from '../../lib/fields';
import { useApiForm } from '../../lib/useApiForm';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { DataTable } from '../../ui/DataTable';
import { CheckboxField, TextAreaField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { Section } from '../../ui/Section';
import { contactSchema, type Contact, type Supplier } from './suppliers';

/** The people to call at a supplier (US-05-03). */
export function Contacts({ supplier, canManage, onReload }: { supplier: Supplier; canManage: boolean; onReload: () => Promise<void> }) {
  const { t } = useTranslation('suppliers');
  const path = `/suppliers/${supplier.id}/contacts`;
  const contacts = supplier.contacts ?? [];
  /** Id of the edited contact, or `new`. */
  const [editing, setEditing] = useState<string | null>(null);
  const [removing, setRemoving] = useState<Contact | null>(null);
  const edited = contacts.find((c) => c.id === editing);
  const actions = {
    header: t('common:actions'),
    cell: (c: Contact) => (
      <div className="flex flex-wrap gap-1">
        <Button variant="quiet" aria-label={t('editContactOf', { name: c.name })} onClick={() => setEditing(c.id)}>
          {t('common:edit')}
        </Button>
        <Button variant="quiet" aria-label={t('removeContactOf', { name: c.name })} onClick={() => setRemoving(c)}>
          {t('common:delete')}
        </Button>
      </div>
    ),
  };
  return (
    <Section
      title={t('contacts')}
      actions={
        canManage && (
          <Button variant="secondary" onClick={() => setEditing('new')}>
            {t('addContact')}
          </Button>
        )
      }
    >
      <DataTable
        caption={t('contacts')}
        rows={contacts}
        empty={t('noContacts')}
        columns={[
          {
            header: t('contactName'),
            cell: (c) => (
              <>
                <bdi className="me-2">{c.name}</bdi>
                {c.isPrimary && <Badge tone="good">{t('primary')}</Badge>}
              </>
            ),
          },
          { header: t('jobTitle'), cell: (c) => <bdi>{c.jobTitle}</bdi> },
          { header: t('phone'), cell: (c) => <bdi dir="ltr">{c.phone}</bdi> },
          { header: t('email'), cell: (c) => <bdi dir="ltr">{c.email}</bdi> },
          { header: t('notes'), cell: (c) => <bdi>{c.notes}</bdi> },
          ...(canManage ? [actions] : []),
        ]}
      />
      {editing && (editing === 'new' || edited) && <ContactDialog key={edited?.eTag} path={path} contact={edited} onReload={onReload} onClose={() => setEditing(null)} />}
      {removing && (
        <ConfirmDialog
          title={t('removeContact')}
          confirmLabel={t('common:delete')}
          danger
          onClose={() => setRemoving(null)}
          onConfirm={async () => {
            await apiFetch(`${path}/${removing.id}`, { method: 'DELETE' });
            await onReload();
          }}
        >
          <p>
            {t('removeContactHelp')} <bdi>{removing.name}</bdi>
          </p>
        </ConfirmDialog>
      )}
    </Section>
  );
}

function ContactDialog({ path, contact: c, onReload, onClose }: { path: string; contact?: Contact; onReload: () => Promise<void>; onClose: () => void }) {
  const { t } = useTranslation('suppliers');
  const { field, register, onSubmit, failure, busy } = useApiForm(
    contactSchema,
    { name: asText(c?.name), jobTitle: asText(c?.jobTitle), phone: asText(c?.phone), email: asText(c?.email), notes: asText(c?.notes), isPrimary: c?.isPrimary ?? false },
    async (body) => {
      await apiFetch(c ? `${path}/${c.id}` : path, { method: c ? 'PUT' : 'POST', body, ifMatch: c?.eTag });
      onClose();
      await onReload();
    },
  );
  return (
    <FormDialog title={t(c ? 'editContact' : 'addContact')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onReload}>
      <TextField label={t('contactName')} maxLength={100} {...field('name')} />
      <TextField label={t('jobTitle')} maxLength={100} {...field('jobTitle')} />
      <TextField label={t('phone')} type="tel" dir="ltr" {...field('phone')} />
      <TextField label={t('email')} type="email" dir="ltr" maxLength={254} {...field('email')} />
      <TextAreaField label={t('notes')} maxLength={500} {...field('notes')} />
      <CheckboxField label={t('isPrimary')} {...register('isPrimary')} />
    </FormDialog>
  );
}
