import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { ReasonDialog } from '../../ui/ReasonDialog';
import { Section } from '../../ui/Section';
import { OVERRIDE_REASON, type PrescriptionAlert } from './alerts';
import { AlertText } from './AlertText';
import type { Prescription } from './prescriptions';
import type { useAlerts } from './useAlerts';
import { useItemName } from './useItemName';

/** What the pharmacist must know about allergies before the verification (US-08-17). It helps to decide; the pharmacist decides. */
export function AlertsSection({ prescription: p, alerts: { query, acknowledge } }: { prescription: Prescription; alerts: ReturnType<typeof useAlerts> }) {
  const { t } = useTranslation('prescriptions');
  const format = useFormatSettings();
  const itemName = useItemName();
  const [chosen, setChosen] = useState<PrescriptionAlert | null>(null);
  const nameOf = (itemId: string) => {
    const item = p.items.find((i) => i.id === itemId);
    return item ? itemName(item) : '';
  };
  const found = query.data;
  const unknown = p.items.filter((i) => i.medicineId && found?.medicinesWithoutIngredients.includes(i.medicineId));
  return (
    <Section title={t('alerts.title')}>
      {query.isError && (
        <div className="space-y-3">
          <ErrorAlert error={query.error} />
          <Button variant="secondary" busy={query.isFetching} onClick={() => void query.refetch()}>
            {t('common:retry')}
          </Button>
        </div>
      )}
      {query.isPending && <p role="status">{t('alerts.checking')}</p>}
      {found && (
        <div className="space-y-3">
          {found.status === 'NoPatient' && <Alert>{t('alerts.noPatient')}</Alert>}
          {found.status === 'Unavailable' && <Alert tone="warning">{t('alerts.unavailable')}</Alert>}
          {found.status === 'Checked' && found.alerts.length === 0 && <p>{t('alerts.none')}</p>}
          {found.alerts.length > 0 && (
            <Alert tone="danger">
              <ul className="space-y-3">
                {found.alerts.map((a) => (
                  <li key={`${a.itemId}${a.alertKey}`}>
                    <AlertText alert={a} medicine={nameOf(a.itemId)} />
                    {!a.acknowledgement && (
                      <Button variant="secondary" className="mt-2 text-ink" aria-label={t('alerts.acknowledgeOf', { name: nameOf(a.itemId) })} onClick={() => setChosen(a)}>
                        {t('alerts.acknowledge')}
                      </Button>
                    )}
                  </li>
                ))}
              </ul>
              {found.mode === 'Block' && <p className="mt-3 font-semibold">{t('alerts.block')}</p>}
              <p className="mt-3 text-sm">{t('alerts.disclaimer')}</p>
            </Alert>
          )}
          {found.unmatchedFreeTextAllergyCount > 0 && <Alert tone="warning">{t('alerts.freeText', { number: formatNumber(found.unmatchedFreeTextAllergyCount, format) })}</Alert>}
          {unknown.length > 0 && (
            <p className="text-sm text-muted">
              {t('alerts.noIngredients')} <bdi>{unknown.map(itemName).join(format.language === 'ar' ? '، ' : ', ')}</bdi>
            </p>
          )}
        </div>
      )}
      {chosen && (
        <ReasonDialog
          title={t('alerts.acknowledge')}
          rule={OVERRIDE_REASON}
          onClose={() => setChosen(null)}
          onSubmit={async (reason) => {
            await acknowledge(chosen, reason);
            setChosen(null);
          }}
        >
          <AlertText alert={chosen} medicine={nameOf(chosen.itemId)} />
          <p>{t('alerts.acknowledgeHelp')}</p>
        </ReasonDialog>
      )}
    </Section>
  );
}
