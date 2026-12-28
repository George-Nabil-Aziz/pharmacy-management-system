import { Link } from 'react-router';
import { useEntityPath } from '../../lib/useEntityPath';

/** Number of a purchase order, as a link for those who may open it. */
export function OrderLink({ order }: { order: { id: string; number: string } }) {
  const path = useEntityPath()({ type: 'PurchaseOrder', id: order.id });
  const number = <bdi dir="ltr">{order.number}</bdi>;
  return path ? (
    <Link to={path} className="text-accent underline print:text-inherit print:no-underline">
      {number}
    </Link>
  ) : (
    number
  );
}
