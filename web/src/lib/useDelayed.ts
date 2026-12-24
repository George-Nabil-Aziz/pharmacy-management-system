import { useEffect, useState } from 'react';

/** The text once typing paused. */
export function useDelayed(text: string, milliseconds = 250): string {
  const [delayed, setDelayed] = useState(text);
  useEffect(() => {
    const timer = setTimeout(() => setDelayed(text), milliseconds);
    return () => clearTimeout(timer);
  }, [text, milliseconds]);
  return delayed;
}
