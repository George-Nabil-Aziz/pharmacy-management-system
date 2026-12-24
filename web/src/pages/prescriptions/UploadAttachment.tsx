import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiUpload } from '../../api/files';
import { formatNumber } from '../../lib/format';
import { useFormatSettings, useOrganizationSetting } from '../../lib/useFormatSettings';
import { ErrorAlert } from '../../ui/Alert';
import { FileButton } from '../../ui/Button';

const TYPES = ['image/jpeg', 'image/png', 'image/heic', 'application/pdf'];

/** Adds a picture or a scan, with the limits of the settings (US-08-05). The server looks at the content of the file, not at its name. */
export function UploadAttachment({ path, count, onUploaded }: { path: string; count: number; onUploaded: () => Promise<unknown> }) {
  const { t } = useTranslation('prescriptions');
  const format = useFormatSettings();
  const maxSizeMb = useOrganizationSetting('PrescriptionAttachmentMaxSizeMb', 10);
  const maxCount = useOrganizationSetting('PrescriptionAttachmentMaxCount', 10);
  /** The part that was sent, from 0 to 1; null while nothing is being sent. */
  const [sent, setSent] = useState<number | null>(null);
  const [failure, setFailure] = useState<unknown>(null);

  const upload = async (file: File) => {
    // Browsers often do not know the type of a HEIC photo; then the server decides.
    const refused = file.type !== '' && !TYPES.includes(file.type) ? 'PRESCRIPTIONS.ATTACHMENT_TYPE_NOT_ALLOWED' : file.size > maxSizeMb * 1024 * 1024 ? 'PRESCRIPTIONS.ATTACHMENT_TOO_LARGE' : null;
    setFailure(refused);
    if (refused) return;
    setSent(0);
    try {
      await apiUpload(`${path}/attachments`, file, setSent);
      await onUploaded();
    } catch (error) {
      setFailure(error);
    } finally {
      setSent(null);
    }
  };

  if (count >= maxCount) return <p className="text-muted">{t('attachments.limit', { count: formatNumber(maxCount, format) })}</p>;
  const busy = sent !== null;
  return (
    <div className="space-y-3">
      <ErrorAlert error={failure} />
      <div className="flex flex-wrap gap-3">
        <FileButton accept="image/*" capture="environment" disabled={busy} onFile={(file) => void upload(file)}>
          {t('attachments.takePhoto')}
        </FileButton>
        <FileButton accept={[...TYPES, '.heic'].join(',')} disabled={busy} onFile={(file) => void upload(file)}>
          {t('attachments.chooseFile')}
        </FileButton>
      </div>
      <p className="text-sm text-muted">{t('attachments.limits', { size: formatNumber(maxSizeMb, format), count: formatNumber(maxCount, format) })}</p>
      {busy && (
        <div role="status">
          <span>{t(sent < 1 ? 'attachments.sending' : 'attachments.saving')}</span>
          <progress aria-label={t('attachments.sending')} max={1} value={sent} className="ms-3 align-middle accent-accent" />
        </div>
      )}
    </div>
  );
}
