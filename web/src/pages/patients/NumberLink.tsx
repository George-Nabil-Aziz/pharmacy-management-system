import { Link } from 'react-router';

/** The number of a document, as a link for those who may open it. */
export function NumberLink({ to, number }: { to: string | null; number: string }) {
  const text = <bdi dir="ltr">{number}</bdi>;
  return to ? (
    <Link to={to} className="whitespace-nowrap text-accent underline">
      {text}
    </Link>
  ) : (
    text
  );
}
