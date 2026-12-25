import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it, vi } from 'vitest';
import { Combobox, type Choice } from './Combobox';

function show(search: (text: string) => Promise<Choice[]>) {
  const onChange = vi.fn();
  render(
    <QueryClientProvider client={new QueryClient()}>
      <Combobox label="Medicine" value={null} onChange={onChange} queryKey={['medicines']} search={search} />
    </QueryClientProvider>,
  );
  return onChange;
}

const amoxicillin = { id: '1', label: 'Amoxicillin' };
const amlodipine = { id: '2', label: 'Amlodipine' };

it('takes a click on a choice while the next search is running', async () => {
  const search = vi.fn((text: string) => (text === 'amox' ? new Promise<Choice[]>(() => {}) : Promise.resolve([amoxicillin])));
  const onChange = show(search);
  await userEvent.type(screen.getByRole('combobox'), 'am');
  const choice = await screen.findByRole('option', { name: 'Amoxicillin' });
  await userEvent.type(screen.getByRole('combobox'), 'ox');
  await waitFor(() => expect(search).toHaveBeenCalledWith('amox'));
  await userEvent.click(choice);
  expect(onChange).toHaveBeenCalledWith(amoxicillin);
});

it('never takes a choice of the search before with Enter', async () => {
  let answer: (choices: Choice[]) => void = () => {};
  const search = vi.fn((text: string) => (text === 'amlo' ? new Promise<Choice[]>((resolve) => (answer = resolve)) : Promise.resolve([amoxicillin])));
  const onChange = show(search);
  await userEvent.type(screen.getByRole('combobox'), 'am');
  await screen.findByRole('option', { name: 'Amoxicillin' });
  await userEvent.type(screen.getByRole('combobox'), 'lo');
  await waitFor(() => expect(search).toHaveBeenCalledWith('amlo'));
  await userEvent.keyboard('{Enter}');
  expect(onChange).not.toHaveBeenCalled();
  answer([amlodipine]);
  await waitFor(() => expect(onChange).toHaveBeenCalledWith(amlodipine));
});
