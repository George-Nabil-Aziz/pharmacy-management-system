import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { formatDate, formatDateTime, formatNumber } from '../../lib/format';
import { useEntityPath } from '../../lib/useEntityPath';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Facts } from '../../ui/Section';
import type { Prescription } from './prescriptions';

/** Everything about a prescription but its items. */
export function PrescriptionFacts({ prescription: p }: { prescription: Prescription }) {
  const { t } = useTranslation('prescriptions');
  const format = useFormatSettings();
  const patientPath = useEntityPath()(p.patientId ? { type: 'Patient', id: p.patientId } : null);
  // The prescription has only the id of the pharmacist; the history has the name.
  const verification = p.verifiedAt ? p.history.findLast((c) => c.toStatus === 'Verified') : undefined;
  const patientName = <bdi>{p.patientName}</bdi>;
  return (
    <Facts
      items={[
        {
          label: t('patient'),
          value: !p.patientId ? (
            t('noPatient')
          ) : patientPath ? (
            <Link to={patientPath} className="text-accent underline">
              {patientName}
            </Link>
          ) : (
            patientName
          ),
        },
        { label: t('prescriber'), value: <bdi>{p.prescriberNameSnapshot}</bdi> },
        { label: t('prescribers.licenseNumber'), value: p.prescriberLicenseSnapshot ? <bdi dir="ltr">{p.prescriberLicenseSnapshot}</bdi> : t('notRecorded') },
        { label: t('prescriptionDate'), value: <bdi>{formatDate(p.prescriptionDate, format)}</bdi> },
        { label: t('expiresOn'), value: <bdi>{formatDate(p.expiresOn, format)}</bdi> },
        { label: t('createdAt'), value: <bdi>{formatDateTime(p.createdAt, format)}</bdi> },
        ...(p.refillsAllowed > 0 ? [{ label: t('refills.used'), value: t('refills.usedOf', { used: formatNumber(p.refillsUsed, format), allowed: formatNumber(p.refillsAllowed, format) }) }] : []),
        ...(verification
          ? [
              { label: t('verifiedBy'), value: <bdi>{verification.changedByName}</bdi> },
              { label: t('verifiedAt'), value: <bdi>{formatDateTime(verification.changedAt, format)}</bdi> },
            ]
          : []),
        { label: t('notes'), value: p.notes ? <bdi className="whitespace-pre-line">{p.notes}</bdi> : t('notRecorded') },
      ]}
    />
  );
}
