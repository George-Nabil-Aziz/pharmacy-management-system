import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { apiFetchWithEtag } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatDateTime, formatMoney, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useHistoryMessage } from '../../lib/useHistoryMessage';
import { useRecord, type Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { ActiveBadge } from '../../ui/Badge';
import { Button, ButtonLink } from '../../ui/Button';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { ReasonDialog } from '../../ui/ReasonDialog';
import { Facts, Section } from '../../ui/Section';
import { Account } from './Account';
import { Contacts } from './Contacts';
import { Performance } from './Performance';
import { REASON, SUPPLIERS, type Supplier } from './suppliers';

/** One supplier with its contacts (US-05-01, US-05-02, US-05-03). */
export function SupplierPage() {
  const { supplierId } = useParams() as { supplierId: string };
  const { query, reload, saved } = useRecord<Supplier>([...SUPPLIERS, 'detail', supplierId], `/suppliers/${supplierId}`);
  return <QueryView query={query}>{({ data }) => <SupplierView key={supplierId} supplier={data} onReload={reload} onSaved={saved} />}</QueryView>;
}

function SupplierView({ supplier: s, onReload, onSaved }: { supplier: Supplier; onReload: () => Promise<void>; onSaved: (supplier: Versioned<Supplier>) => void }) {
  const { t } = useTranslation('suppliers');
  const format = useFormatSettings();
  const queries = useQueryClient();
  const canManage = useCan('procurement.suppliers.manage');
  const seesCredit = useCan('procurement.supplier-ledger.read');
  const seesOrders = useCan('procurement.purchase-orders.read');
  const [changing, setChanging] = useState(false);
  const [message, setMessage] = useState(useHistoryMessage());
  const active = s.status === 'Active';
  const action = active ? 'deactivate' : 'reactivate';
  const other = localName({ nameAr: s.nameEn, nameEn: s.nameAr }, format.language);
  const name = localName(s, format.language);
  const text = (value: string | null, dir?: 'ltr') =>
    value ? (
      <bdi dir={dir} className="whitespace-pre-wrap">
        {value}
      </bdi>
    ) : (
      t('common:none')
    );
  return (
    <>
      <PageHeader
        title={name}
        description={
          <div className="space-y-2">
            {other !== name && (
              <p>
                <bdi>{other}</bdi>
              </p>
            )}
            <ActiveBadge active={active} />
          </div>
        }
      >
        {canManage && (
          <>
            <ButtonLink to={`/suppliers/${s.id}/edit`} variant="secondary">
              {t('edit')}
            </ButtonLink>
            <Button variant={active ? 'danger' : 'secondary'} onClick={() => setChanging(true)}>
              {t(`common:${action}`)}
            </Button>
          </>
        )}
      </PageHeader>
      <div className="mb-4 space-y-3 empty:hidden">
        {message && <Alert>{t(`messages.${message}`)}</Alert>}
        {!active && (
          <Alert tone="warning">
            {t('inactiveSince', { date: s.deactivatedAt ? formatDateTime(s.deactivatedAt, format) : '' })} <bdi>{s.deactivationReason}</bdi>
          </Alert>
        )}
      </div>
      <Section title={t('details')}>
        <Facts
          items={[
            { label: t('code'), value: text(s.code, 'ltr') },
            { label: t('phone'), value: text(s.phone, 'ltr') },
            { label: t('email'), value: text(s.email, 'ltr') },
            { label: t('address'), value: text(s.address) },
            { label: t('taxRegistrationNumber'), value: text(s.taxRegistrationNumber, 'ltr') },
            { label: t('commercialRegistrationNumber'), value: text(s.commercialRegistrationNumber, 'ltr') },
            { label: t('paymentTerms'), value: t('days', { count: s.paymentTermsDays, number: formatNumber(s.paymentTermsDays, format) }) },
            ...(seesCredit ? [{ label: t('creditLimit'), value: s.creditLimit === undefined ? t('noLimit') : <bdi>{formatMoney(s.creditLimit, format)}</bdi> }] : []),
            { label: t('notes'), value: text(s.notes) },
          ]}
        />
      </Section>
      {seesCredit && <Account supplier={s} />}
      {seesOrders && <Performance supplierId={s.id} />}
      <Contacts supplier={s} canManage={canManage} onReload={onReload} />
      {changing && (
        <ReasonDialog
          title={t(action)}
          submitLabel={t(`common:${action}`)}
          rule={REASON}
          danger={active}
          onClose={() => setChanging(false)}
          onSubmit={async (reason) => {
            onSaved(await apiFetchWithEtag<Supplier>(`/suppliers/${s.id}/${action}`, { method: 'POST', body: { reason } }));
            setChanging(false);
            setMessage(null);
            void queries.invalidateQueries({ queryKey: [...SUPPLIERS, 'list'] });
          }}
        >
          <p>{t(`${action}Help`)}</p>
        </ReasonDialog>
      )}
    </>
  );
}
