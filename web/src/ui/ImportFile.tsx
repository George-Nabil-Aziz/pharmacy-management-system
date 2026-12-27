import { useTranslation } from 'react-i18next';
import { DataTable } from './DataTable';

/** That a file is on its way, and then that the server works on it. */
export function UploadStatus({ sent, sending, working }: { sent: number; sending: string; working: string }) {
  return (
    <div role="status">
      {sent < 1 ? sending : working}
      <progress aria-label={sending} max={1} value={sent} className="ms-3 align-middle accent-accent" />
    </div>
  );
}

interface FileColumn {
  id: string;
  required: boolean;
  meaning: string;
}

/** Explains the columns of an import file. `headers`: column, required, meaning. */
export function FileColumns({ caption, headers, columns }: { caption: string; headers: [string, string, string]; columns: FileColumn[] }) {
  const { t } = useTranslation();
  return (
    <DataTable
      caption={caption}
      rows={columns}
      empty=""
      columns={[
        { header: headers[0], cell: (c) => <code dir="ltr">{c.id}</code> },
        { header: headers[1], cell: (c) => t(c.required ? 'yes' : 'no') },
        { header: headers[2], cell: (c) => <span className="block min-w-48">{c.meaning}</span> },
      ]}
    />
  );
}
