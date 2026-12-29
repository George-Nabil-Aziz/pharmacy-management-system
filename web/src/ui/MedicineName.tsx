import { Link } from 'react-router';
import { useMedicineNames, type TradeNames } from '../lib/useMedicineNames';

/** The name of a medicine with its other name below it; a link when `to` is given. */
export function MedicineName({ medicine, to }: { medicine: TradeNames; to?: string }) {
  const { primary, secondary } = useMedicineNames()(medicine);
  return (
    <>
      {to ? (
        <Link to={to} className="text-accent underline">
          <bdi data-name>{primary}</bdi>
        </Link>
      ) : (
        <bdi data-name>{primary}</bdi>
      )}
      {secondary && (
        <span className="block text-sm text-muted">
          <bdi>{secondary}</bdi>
        </span>
      )}
    </>
  );
}
