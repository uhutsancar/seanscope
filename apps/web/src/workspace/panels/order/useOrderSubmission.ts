import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { paperKeys, type Order } from '../../../paper/api';
import { defaultSubmitDeps, submitOrder, type OrderRequest } from '../../../paper/orderSubmit';

export type SubmitState =
  | { phase: 'idle' }
  | { phase: 'sending' }
  | { phase: 'uncertain' }
  | { phase: 'accepted'; order: Order }
  | { phase: 'refused'; message: string }
  | { phase: 'unknown' };

export const isBusy = (state: SubmitState) => state.phase === 'sending' || state.phase === 'uncertain';

/** Runs one confirmed ticket to a definite answer and refreshes the account panels whatever the answer was. */
export function useOrderSubmission() {
  const queryClient = useQueryClient();
  const [state, setState] = useState<SubmitState>({ phase: 'idle' });

  const submit = async (request: OrderRequest, key: string): Promise<SubmitState> => {
    setState({ phase: 'sending' });
    const outcome = await submitOrder(
      request,
      key,
      defaultSubmitDeps(() => {
        setState({ phase: 'uncertain' });
      }),
    );
    void queryClient.invalidateQueries({ queryKey: paperKeys.all });
    const next: SubmitState =
      outcome.kind === 'accepted'
        ? { phase: 'accepted', order: outcome.order }
        : outcome.kind === 'refused'
          ? { phase: 'refused', message: outcome.message }
          : { phase: 'unknown' };
    setState(next);
    return next;
  };

  return {
    state,
    submit,
    reset: () => {
      setState({ phase: 'idle' });
    },
  };
}
