import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch } from '../../api/client';
import { useCan } from '../../auth/session';
import { ErrorAlert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { useBranchHeader } from './patients';

/** The national ID, masked until somebody asks for all of it; the server records who did (US-07-13). */
export function NationalId({ patientId, masked }: { patientId: string; masked: string }) {
  const { t } = useTranslation('patients');
  const branch = useBranchHeader();
  const canReveal = useCan('patients.profiles.manage');
  const [state, setState] = useState<{ number?: string; failure?: unknown; busy?: boolean }>({});
  const reveal = async () => {
    setState({ busy: true });
    try {
      setState({ number: (await apiFetch<{ nationalId: string }>(`/patients/${patientId}/national-id/reveal`, { method: 'POST', ...branch })).nationalId });
    } catch (failure) {
      setState({ failure });
    }
  };
  return (
    <span className="flex flex-wrap items-center gap-2">
      <bdi dir="ltr">{state.number ?? masked}</bdi>
      {canReveal &&
        (state.number ? (
          <Button variant="quiet" onClick={() => setState({})}>
            {t('nationalIdHide')}
          </Button>
        ) : (
          <Button variant="quiet" busy={state.busy} title={t('nationalIdLogged')} onClick={() => void reveal()}>
            {t('nationalIdShow')}
          </Button>
        ))}
      <ErrorAlert error={state.failure} />
    </span>
  );
}
