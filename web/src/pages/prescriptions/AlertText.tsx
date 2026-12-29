import { useTranslation } from 'react-i18next';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import type { PrescriptionAlert } from './alerts';

/** Which allergy it is, and who took the medicine as right in spite of it. */
export function AlertText({ alert: a, medicine }: { alert: PrescriptionAlert; medicine: string }) {
  const { t } = useTranslation(['prescriptions', 'patients']);
  const { language } = useFormatSettings();
  return (
    <>
      <p>
        <bdi className="font-semibold">{medicine}</bdi> — <bdi>{localName({ nameEn: a.allergenDescription, nameAr: a.allergenDescriptionAr }, language)}</bdi>
        {a.severity && <> · {t(`patients:allergies.severities.${a.severity}`)}</>}
        {a.reaction && (
          <>
            {' '}
            · <bdi>{a.reaction}</bdi>
          </>
        )}
      </p>
      {a.acknowledgement && (
        <p className="text-sm">
          {t('alerts.acknowledgedBy', { name: a.acknowledgement.by })} <bdi>{a.acknowledgement.reason}</bdi>
        </p>
      )}
    </>
  );
}
