import { useRunTracker } from '../lib/runTracker';

export { POLL_MS } from '../lib/runTracker';

const plural = (n: number, word: string) => `${n} ${word}${n === 1 ? '' : 's'}`;

/** "Run now" in the header, plus the progress and outcome of whichever run the app is following. */
export function RunButton() {
  const { run, active, finished, startError, start } = useRunTracker();
  const reprocess = run?.kind === 'ReprocessReview';

  return (
    <div className="run-now">
      <button type="button" className="button button-primary" onClick={() => start('new-emails')} disabled={active} aria-busy={active}>
        {active ? 'Running…' : 'Run now'}
      </button>
      <div className="run-status" role="status" aria-live="polite">
        {active && (
          <span>
            {run ? (
              <>
                {run.status === 'Queued' ? 'Queued' : reprocess ? 'Reprocessing review items' : 'Processing'}: {run.emailsProcessed} of {run.emailsRead}{' '}
                emails · rules {run.byRules} · LLM {run.byLlm}
              </>
            ) : (
              'Starting…'
            )}
          </span>
        )}
        {!active && finished?.status === 'Completed' && (
          <span className="run-done">
            {finished.kind === 'ReprocessReview'
              ? `Done: reprocessed ${plural(finished.emailsProcessed, 'review item')}, ${finished.inReview} still need review.`
              : `Done: ${plural(finished.emailsProcessed, 'new email')}, ${finished.inReview} sent to review.`}
          </span>
        )}
        {!active && finished?.status === 'Failed' && <span className="run-failed">Run failed: {finished.errorMessage ?? 'unknown error'}</span>}
        {!active && startError && <span className="run-failed">{startError}</span>}
      </div>
    </div>
  );
}
