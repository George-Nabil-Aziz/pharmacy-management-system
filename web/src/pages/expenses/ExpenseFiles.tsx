import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetchBlob, apiUpload } from '../../api/files';
import { formatDateTime, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useObjectUrl } from '../../lib/useObjectUrl';
import { ErrorAlert } from '../../ui/Alert';
import { Button, FileButton } from '../../ui/Button';
import { QueryView } from '../../ui/QueryView';
import { MAX_ATTACHMENTS, MAX_SIZE_MB, type Expense } from './expenses';

const TYPES = ['image/jpeg', 'image/png', 'application/pdf'];

/** Photos and PDFs of the receipts of an expense. They can be added and shown, never removed. */
export function ExpenseFiles({ path, expense, readOnly = false, onChanged }: { path: string; expense: Expense; readOnly?: boolean; onChanged: (expense: Expense) => void }) {
  const { t } = useTranslation('expenses');
  const format = useFormatSettings();
  const [sending, setSending] = useState(false);
  const [failure, setFailure] = useState<unknown>(null);
  const [shown, setShown] = useState<string | null>(null);
  const upload = async (file: File) => {
    const refused = (file.type !== '' && !TYPES.includes(file.type)) || file.size > MAX_SIZE_MB * 1024 * 1024 ? 'FINANCE.ATTACHMENT_INVALID' : null;
    setFailure(refused);
    if (refused) return;
    setSending(true);
    try {
      onChanged(await apiUpload<Expense>(`${path}/attachments`, file, () => undefined));
    } catch (error) {
      setFailure(error);
    } finally {
      setSending(false);
    }
  };
  const name = (index: number) => t('files.name', { number: formatNumber(index + 1, format) });
  return (
    <div className="space-y-4">
      <ErrorAlert error={failure} />
      {expense.attachments.length === 0 && <p className="text-muted">{t('files.empty')}</p>}
      <ul className="space-y-3">
        {expense.attachments.map((a, i) => (
          <li key={a.id}>
            <Button variant="secondary" aria-expanded={shown === a.id} onClick={() => setShown(shown === a.id ? null : a.id)}>
              {name(i)}
            </Button>{' '}
            <bdi className="text-sm text-muted">{formatDateTime(a.createdAt, format)}</bdi>
            {shown === a.id && (
              <div className="mt-3">
                <ExpenseFile path={`${path}/attachments/${a.id}`} name={name(i)} contentType={a.contentType} />
              </div>
            )}
          </li>
        ))}
      </ul>
      {!readOnly && expense.attachments.length < MAX_ATTACHMENTS && (
        <div className="flex flex-wrap items-center gap-3">
          <FileButton accept="image/*" capture="environment" disabled={sending} onFile={(file) => void upload(file)}>
            {t('files.takePhoto')}
          </FileButton>
          <FileButton accept={TYPES.join(',')} disabled={sending} onFile={(file) => void upload(file)}>
            {t('files.choose')}
          </FileButton>
          {sending && <p role="status">{t('files.sending')}</p>}
          <p className="text-sm text-muted">{t('files.limits', { size: formatNumber(MAX_SIZE_MB, format), count: formatNumber(MAX_ATTACHMENTS, format) })}</p>
        </div>
      )}
    </div>
  );
}

function ExpenseFile({ path, name, contentType }: { path: string; name: string; contentType: string }) {
  const file = useQuery({ queryKey: ['expense-file', path], queryFn: () => apiFetchBlob(path), gcTime: 0, staleTime: Infinity, retry: false });
  const url = useObjectUrl(file.data);
  return (
    <QueryView query={file}>
      {() =>
        url &&
        (contentType === 'application/pdf' ? (
          <iframe src={url} title={name} className="h-[60vh] w-full rounded-md border border-line" />
        ) : (
          <img src={url} alt={name} className="max-h-[60vh] max-w-full rounded-md border border-line" />
        ))
      }
    </QueryView>
  );
}
