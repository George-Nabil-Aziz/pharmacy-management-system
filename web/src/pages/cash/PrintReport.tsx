import { useTranslation } from 'react-i18next';
import { printPage } from '../../lib/print';
import { Button } from '../../ui/Button';

/** Prints the ReportView of the page. */
export function PrintReport() {
  const { t } = useTranslation('cash');
  return (
    <>
      <Button variant="secondary" onClick={() => printPage('Thermal80mm')}>
        {t('printReceipt')}
      </Button>
      <Button variant="secondary" onClick={() => printPage('A4')}>
        {t('printA4')}
      </Button>
    </>
  );
}
