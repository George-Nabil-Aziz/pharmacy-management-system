import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatDateTime, formatNumber, type FormatSettings } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { DataTable } from '../../ui/DataTable';
import { Dialog, DialogActions } from '../../ui/Dialog';
import { Section } from '../../ui/Section';
import { AttachmentViewer } from './AttachmentViewer';
import { canAttach, canRemoveAttachment, isViewable, type Attachment, type Prescription } from './prescriptions';
import { UploadAttachment } from './UploadAttachment';
import { useAttachmentName } from './useAttachmentName';

const SCAN_TONES = { Pending: 'neutral', Clean: 'good', Infected: 'danger', ScanFailed: 'warning', NotScanned: 'neutral' } as const;

/** The pictures and scans of a prescription (US-08-05, US-08-06). */
export function Attachments({ path, prescription: p, onChanged }: { path: string; prescription: Prescription; onChanged: () => Promise<unknown> }) {
  const { t } = useTranslation('prescriptions');
  const format = useFormatSettings();
  const canCreate = useCan('prescriptions.prescriptions.create');
  const [open, setOpen] = useState<{ action: 'show' | 'remove'; attachment: Attachment } | null>(null);
  const nameOf = useAttachmentName();
  return (
    <Section title={t('attachments.title')}>
      <DataTable
        caption={t('attachments.title')}
        rows={p.attachments.map((a) => ({ ...a, id: a.attachmentId, label: nameOf(a, p.attachments) }))}
        empty={t('attachments.empty')}
        columns={[
          {
            header: t('attachments.file'),
            cell: (a) => (
              <>
                {a.label} {a.isDuplicate && <Badge>{t('attachments.duplicate')}</Badge>}
              </>
            ),
          },
          { header: t('attachments.size'), cell: (a) => <bdi>{sizeText(a.sizeBytes, format, t)}</bdi> },
          { header: t('attachments.uploadedAt'), cell: (a) => <bdi>{formatDateTime(a.uploadedAt, format)}</bdi> },
          { header: t('attachments.scan'), cell: (a) => <Badge tone={SCAN_TONES[a.scanStatus]}>{t(`attachments.scanStatuses.${a.scanStatus}`)}</Badge> },
          {
            header: t('common:actions'),
            cell: (a) => (
              <div className="flex flex-wrap gap-2">
                {isViewable(a) && (
                  <Button variant="quiet" aria-label={t('attachments.showOf', { name: a.label })} onClick={() => setOpen({ action: 'show', attachment: a })}>
                    {t('attachments.show')}
                  </Button>
                )}
                {canCreate && canRemoveAttachment(p.status) && (
                  <Button variant="quiet" aria-label={t('attachments.removeOf', { name: a.label })} onClick={() => setOpen({ action: 'remove', attachment: a })}>
                    {t('attachments.remove')}
                  </Button>
                )}
              </div>
            ),
          },
        ]}
      />
      {p.attachments.length > 0 && <p className="mt-2 text-sm text-muted">{t('attachments.logged')}</p>}
      {p.attachments.some((a) => a.scanStatus === 'NotScanned') && <p className="mt-1 text-sm text-muted">{t('attachments.notScannedHelp')}</p>}
      {(['Pending', 'Infected', 'ScanFailed'] as const).map((s) => p.attachments.some((a) => a.scanStatus === s) && <p key={s} className="mt-1 text-sm text-muted">{t(`attachments.scanHelp.${s}`)}</p>)}
      {canCreate && canAttach(p.status) && (
        <div className="mt-4">
          <UploadAttachment path={path} count={p.attachments.length} onUploaded={onChanged} />
        </div>
      )}
      {open?.action === 'show' && (
        <Dialog title={t('attachments.pictureOf', { number: p.number })} onClose={() => setOpen(null)} wide>
          <AttachmentViewer path={path} attachment={open.attachment} number={p.number} />
          <DialogActions>
            <Button variant="secondary" onClick={() => setOpen(null)}>
              {t('common:close')}
            </Button>
          </DialogActions>
        </Dialog>
      )}
      {open?.action === 'remove' && (
        <ConfirmDialog
          title={t('attachments.removeTitle')}
          confirmLabel={t('attachments.remove')}
          danger
          onClose={() => setOpen(null)}
          onConfirm={async () => {
            await apiFetch(`${path}/attachments/${open.attachment.attachmentId}`, { method: 'DELETE' });
            await onChanged();
          }}
        >
          <p>{t('attachments.removeHelp')}</p>
        </ConfirmDialog>
      )}
    </Section>
  );
}

function sizeText(bytes: number, format: FormatSettings, t: (key: string, values: { size: string }) => string): string {
  const kilobytes = Math.max(1, Math.round(bytes / 1024));
  return kilobytes < 1024 ? t('attachments.kilobytes', { size: formatNumber(kilobytes, format) }) : t('attachments.megabytes', { size: formatNumber(Math.round(kilobytes / 102.4) / 10, format) });
}
