import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetchBlob } from '../../api/files';
import { useObjectUrl } from '../../lib/useObjectUrl';
import { Button } from '../../ui/Button';
import { QueryView } from '../../ui/QueryView';
import type { Attachment } from './prescriptions';

interface Props {
  /** `/branches/{id}/prescriptions/{id}` */
  path: string;
  attachment: Attachment;
  /** Number of the prescription; the name of the file when it is saved. */
  number: string;
}

/**
 * Shows a picture or scan of a prescription (US-08-06). Opening it is logged, so it is read once and only when it is shown;
 * it is forgotten as soon as this closes.
 */
export function AttachmentViewer({ path, attachment: { attachmentId, contentType }, number }: Props) {
  const { t } = useTranslation('prescriptions');
  const file = useQuery({
    queryKey: ['prescription-file', attachmentId],
    queryFn: () => apiFetchBlob(`${path}/attachments/${attachmentId}/content`),
    gcTime: 0,
    staleTime: Infinity,
    retry: false,
  });
  const url = useObjectUrl(file.data);
  const [enlarged, setEnlarged] = useState(false);
  const [unreadable, setUnreadable] = useState(false);
  return (
    <QueryView query={file}>
      {() => {
        if (!url) return null;
        if (contentType === 'application/pdf') return <iframe src={url} title={t('attachments.pdfOf', { number })} className="h-[60vh] w-full rounded-md border border-line" />;
        if (unreadable) {
          return (
            <div className="space-y-3 rounded-md border border-line p-4">
              <p>{t('attachments.unreadable')}</p>
              <a href={url} download={`${number}.${contentType.split('/')[1]}`} className="text-accent underline">
                {t('attachments.save')}
              </a>
            </div>
          );
        }
        return (
          <div className="space-y-2">
            <div className="max-h-[60vh] overflow-auto rounded-md border border-line bg-page" tabIndex={0} role="group" aria-label={t('attachments.pictureOf', { number })}>
              <img src={url} alt={t('attachments.pictureOf', { number })} className={enlarged ? 'max-w-none' : 'mx-auto max-w-full'} onError={() => setUnreadable(true)} />
            </div>
            <Button variant="secondary" aria-pressed={enlarged} onClick={() => setEnlarged(!enlarged)}>
              {t('attachments.fullSize')}
            </Button>
          </div>
        );
      }}
    </QueryView>
  );
}
