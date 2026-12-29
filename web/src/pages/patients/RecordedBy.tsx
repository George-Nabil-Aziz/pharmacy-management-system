import { formatDateTime } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';

/** Who wrote a medical record, and when. */
export function RecordedBy({ name, at }: { name: string; at: string }) {
  const format = useFormatSettings();
  return (
    <>
      <bdi>{name}</bdi>
      <span className="block text-sm text-muted">
        <bdi>{formatDateTime(at, format)}</bdi>
      </span>
    </>
  );
}
