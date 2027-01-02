import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { Link, Navigate, useLocation, useNavigate, useParams } from 'react-router-dom';
import { useMutation, useQuery } from '@tanstack/react-query';
import { ArrowLeft, Loader2 } from 'lucide-react';
import { allowClaude, claudeRefusal, disconnectClaude, getClaude, type ClaudeAccess, type ClaudeStatus } from '@/app/api/claude';
import { servesDemoData } from '@/app/api/apiClient';
import { LoadFailed } from '@/app/components/LoadFailed';
import { MAIN_CONTENT_ID } from '@/app/components/SkipLink';
import { useDocumentTitle } from '@/app/hooks/useDocumentTitle';
import { useFormat, useT } from '@/app/i18n';
import { clearSession, getCurrentUser } from '@/app/lib/auth';
import { leaveFor } from '@/app/lib/leavePage';

const PRIMARY = 'w-full inline-flex h-11 items-center justify-center gap-2 rounded-xl bg-orange-600 px-6 font-semibold text-white hover:bg-orange-500 disabled:opacity-60';
const SECONDARY = 'w-full inline-flex h-11 items-center justify-center rounded-xl border-2 border-slate-200 px-6 font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-60';
const LINK = 'text-sm font-medium text-orange-700 hover:text-orange-800';
/** The server takes no more (AssistantConnections): Claude asks each of them for every answer. */
const MOST_PLACES = 10;

/**
 * Where a person lets Claude use the CRM as them. Claude sends their browser here with a
 * challenge in the path; "Allow" takes them back to it with a one-time code. Without a
 * challenge the page shows what is connected, and ends it.
 */
export default function ConnectClaude() {
  const { challenge } = useParams();
  const { t } = useT();
  const location = useLocation();
  const navigate = useNavigate();
  useDocumentTitle(null, 'Claude');
  const demo = servesDemoData();
  const claude = useQuery({ queryKey: ['claude'], queryFn: ({ signal }) => getClaude({ signal }), enabled: !demo });

  // The session ended meanwhile (the first request clears one that has expired).
  if (!getCurrentUser()) return <Navigate to="/login" replace state={{ from: location }} />;

  /** Through the normal sign-in, which comes back here (lib/inviteLink). */
  const signIn = () => {
    clearSession();
    navigate('/login', { replace: true, state: { from: location } });
  };

  let title = t('claude.title');
  let content: ReactNode;
  if (demo) content = <SignInFirst why={t('claude.demo')} onSignIn={signIn} />;
  else if (claudeRefusal(claude.error) === 'not_open') content = <p className="text-slate-600">{t('claude.closed')}</p>;
  else if (claude.isError) content = <LoadFailed what="Claude" error={claude.error} onRetry={() => void claude.refetch()} retrying={claude.isFetching} />;
  else if (!claude.data) content = <Loader2 className="mx-auto h-6 w-6 animate-spin text-orange-600" aria-label={t('common.loading')} />;
  else if (!challenge) {
    title = claude.data.connections.length > 0 ? t('claude.connected') : t('claude.notConnected');
    content = <Connections status={claude.data} onChanged={() => void claude.refetch()} />;
  }
  else if (claude.data.signInAgain) content = <SignInFirst why={t('claude.again')} onSignIn={signIn} />;
  else content = <Allow status={claude.data} challenge={challenge} onSignIn={signIn} />;

  return (
    <div className="min-h-screen bg-gradient-to-b from-orange-50/80 to-slate-50 dark:from-slate-900 dark:to-slate-950 flex flex-col">
      <header className="w-full px-[var(--page-padding)] py-[var(--header-block-padding-y)]" role="banner">
        <Link
          to="/organizations"
          className="flex items-center gap-2 text-slate-600 hover:text-slate-900 transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-orange-500 focus-visible:ring-offset-2 rounded-lg"
        >
          <ArrowLeft className="w-5 h-5" aria-hidden />
          {t('claude.back')}
        </Link>
      </header>
      <main
        id={MAIN_CONTENT_ID}
        className="flex-1 flex items-center justify-center px-[var(--page-padding)] py-[var(--main-block-padding-y)]"
        tabIndex={-1}
      >
        <div className="w-full max-w-md bg-white rounded-2xl shadow-sm border border-slate-200 p-6 sm:p-8">
          <h1 className="text-xl font-bold text-slate-900 mb-4" aria-live="polite">{title}</h1>
          {content}
        </div>
      </main>
    </div>
  );
}

/** `late`: in place of the form that was just sent, so the focus goes on from there. */
function SignInFirst({ why, onSignIn, late }: { why: string; onSignIn: () => void; late?: boolean }) {
  const { t } = useT();
  return (
    <div className="space-y-6">
      <p id="claude-why" className="text-slate-600">{why}</p>
      <button type="button" className={PRIMARY} aria-describedby="claude-why" autoFocus={late} onClick={onSignIn}>{t('claude.signInAgain')}</button>
    </div>
  );
}

function Allow({ status, challenge, onSignIn }: { status: ClaudeStatus; challenge: string; onSignIn: () => void }) {
  const { t, tx } = useT();
  const open = status.places.filter((p) => p.open && !p.ssoSignInNeeded);
  const others = status.places.filter((p) => !open.includes(p));
  const [access, setAccess] = useState<ClaudeAccess>('read');
  // All of theirs: with one left out, Claude would say that there is nothing where there is something.
  const [places, setPlaces] = useState(() => open.slice(0, MOST_PLACES).map((p) => p.id));
  const isFull = places.length === MOST_PLACES;
  // Two presses in one moment both come before the page shows that it is busy, and would make two codes.
  const pressed = useRef(false);
  const allow = useMutation({ mutationFn: allowClaude, onSuccess: ({ continueTo }) => leaveFor(continueTo), onError: () => { pressed.current = false; } });
  // Still busy once it worked: the browser is leaving.
  const busy = allow.isPending || allow.isSuccess;
  // After Back, a browser can show this page as it was left: pressed, and with nothing left to press.
  useEffect(() => {
    const startAfresh = ({ persisted }: PageTransitionEvent) => { if (persisted) window.location.reload(); };
    window.addEventListener('pageshow', startAfresh);
    return () => window.removeEventListener('pageshow', startAfresh);
  }, []);
  const refusal = claudeRefusal(allow.error);

  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (pressed.current) return;
    pressed.current = true;
    allow.mutate({ challenge, access, places });
  };

  if (refusal === 'sign_in_again') return <SignInFirst late why={t('claude.again')} onSignIn={onSignIn} />;
  if (refusal === 'sso_required') return <SignInFirst late why={t('claude.ssoRequired')} onSignIn={onSignIn} />;
  if (open.length === 0 && others.some((p) => p.open)) return <SignInFirst why={t('claude.ssoRequired')} onSignIn={onSignIn} />;
  return (
    <form onSubmit={submit} className="space-y-6">
      <div>
        <p className="text-slate-600 break-words">{tx('claude.signedInAs', { name: status.account.name, email: status.account.email, b: (words) => <strong>{words}</strong> })}</p>
        <button type="button" className={LINK} onClick={onSignIn}>{t('claude.otherAccount')}</button>
      </div>

      {open.length === 0 ? <p className="text-slate-600">{t('claude.noPlace')}</p> : (
        <>
          <p className="text-slate-600">{t('claude.sees')}</p>
          <fieldset className="space-y-2">
            <legend className="mb-2 font-semibold text-slate-900">{t('claude.where')}</legend>
            {open.map((p) => (
              // At least one: without any, the browser asks for the first that can be ticked.
              <Choice key={p.id} several group="place" text={p.name} required={places.length === 0} checked={places.includes(p.id)}
                {...(isFull && !places.includes(p.id) && { disabled: true, hint: t('claude.placesFull') })}
                onChoose={() => setPlaces((was) => (was.includes(p.id) ? was.filter((id) => id !== p.id) : [...was, p.id]))} />
            ))}
            {others.map((p) => <Choice key={p.id} several group="place" text={p.name} hint={t(p.open ? 'claude.placeSso' : 'claude.placeClosed')} disabled />)}
          </fieldset>
          {status.changes ? (
            <fieldset className="space-y-2">
              <legend className="mb-2 font-semibold text-slate-900">{t('claude.what')}</legend>
              <Choice group="access" text={t('claude.read')} checked={access === 'read'} onChoose={() => setAccess('read')} />
              <Choice group="access" text={t('claude.change')} hint={t('claude.changeHint')} checked={access === 'change'} onChoose={() => setAccess('change')} />
            </fieldset>
          ) : <p className="text-slate-600">{t('claude.readOnly')}</p>}
          <p className="text-sm text-slate-500">
            {tx('claude.lasts', { address: <span className="whitespace-nowrap">{window.location.host}/connect-claude</span> })}
          </p>
        </>
      )}

      {allow.isError && <p className="text-sm text-red-700" role="alert">{t('claude.failed')}</p>}
      <div className="space-y-3">
        {open.length > 0 && (
          <button type="submit" className={PRIMARY} disabled={busy}>
            {busy && <Loader2 className="h-4 w-4 animate-spin" aria-hidden />}
            {busy ? t('claude.leaving') : t('claude.allow')}
          </button>
        )}
        <button type="button" className={SECONDARY} disabled={busy} onClick={() => leaveFor(status.cancelTo)}>{t('common.cancel')}</button>
      </div>
    </form>
  );
}

/** One of a group, or with `several` as many as they like. */
function Choice({ group, several = false, text, hint, checked = false, disabled, required = !several, onChoose }: {
  group: string; several?: boolean; text: string; hint?: string; checked?: boolean; disabled?: boolean; required?: boolean; onChoose?: () => void;
}) {
  return (
    <label className={`flex items-start gap-3 rounded-xl border p-3 ${checked ? 'border-orange-500 bg-orange-50' : 'border-slate-200'} ${disabled ? 'opacity-60' : 'cursor-pointer'}`}>
      <input type={several ? 'checkbox' : 'radio'} name={group} required={required} className="mt-0.5 h-5 w-5 shrink-0 accent-orange-600" checked={checked} disabled={disabled} onChange={() => onChoose?.()} />
      <span className="min-w-0 break-words text-slate-900">
        {text}
        {hint && <span className="block text-sm text-slate-500">{hint}</span>}
      </span>
    </label>
  );
}

function Connections({ status, onChanged }: { status: ClaudeStatus; onChanged: () => void }) {
  const { t } = useT();
  const format = useFormat();
  const end = useMutation({ mutationFn: disconnectClaude, onSettled: onChanged });
  const day = (iso: string) => format.date(iso, 'long');
  const connected = status.connections.length > 0;
  return (
    <div className="space-y-4 text-slate-600">
      {status.connections.map((c, i) => (
        // Several workspaces are allowed in one moment, and two can have the same name.
        <div key={`${c.since} ${i}`} className="rounded-xl border border-slate-200 p-3">
          <p className="break-words font-medium text-slate-900">{c.place}</p>
          <p>{c.access === 'change' && status.changes ? t('claude.mayChange') : t('claude.mayRead')}</p>
          <p className="text-sm">
            {t('claude.since', { since: day(c.since), until: day(c.until) })}{' '}
            {c.lastUsed ? t('claude.lastUsed', { date: day(c.lastUsed) }) : t('claude.notUsed')}
          </p>
        </div>
      ))}
      {end.isError && <p className="text-sm text-red-700" role="alert">{t('claude.failed')}</p>}
      {connected ? (
        <button type="button" className={SECONDARY} disabled={end.isPending} onClick={() => end.mutate()}>{t('claude.disconnect')}</button>
      ) : <p>{t('claude.startThere')}</p>}
    </div>
  );
}
