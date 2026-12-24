import { useTranslation } from 'react-i18next';
import { formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import type { Attachment } from './prescriptions';

/** Attachments have no names of their own: `Photo 1`, `PDF file 2`. */
export function useAttachmentName() {
  const { t } = useTranslation('prescriptions');
  const format = useFormatSettings();
  return (attachment: Attachment, all: Attachment[]) =>
    t('attachments.nameOf', { type: t(attachment.contentType === 'application/pdf' ? 'attachments.pdf' : 'attachments.photo'), number: formatNumber(all.findIndex((a) => a.attachmentId === attachment.attachmentId) + 1, format) });
}
