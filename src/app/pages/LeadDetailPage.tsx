import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useNavigate, useParams, useLocation, Link } from 'react-router-dom';
import { AnimatePresence, motion } from 'motion/react';
import {
  ArrowLeft, Mail, Phone, Building2, Sparkles, Trash2,
  User as UserIcon, CheckCircle2, Loader2, Pencil, Plus, Calendar,
  MessageSquarePlus, FileText, Clock, UserPlus, Copy, Check, AlertCircle,
  ArrowRightCircle, Eye, Store, MapPin, UserRound, Globe, Handshake, History, Undo2, Info,
} from 'lucide-react';
import { toast } from 'sonner';
import { ApiError } from '@/app/api/apiClient';
import { isEditConflict, showEditConflict } from '@/app/lib/editConflict';
import { whenChosen } from '@/app/lib/whenChosen';
import { NextActionsSlot } from '@/app/salesAgent/NextActionsSlot';
import AppHeader from '@/app/components/AppHeader';
import { RecordSkeleton } from '@/app/components/PageSkeleton';
import { PageTransition } from '@/app/components/PageTransition';
import { MAIN_CONTENT_ID } from '@/app/components/SkipLink';
import {
  getLeadById, updateLead, assignLead, deleteLead, unconvertLead,
  getCompanies, getContacts, getLeadStatuses, getLeadSources,
  getActivitiesByLead, createActivity,
  getTasksByLead, createTask, updateTask, deleteTask,
  setLeadReferral,
  messages,
} from '@/app/api';
import type { Lead, Company, Contact, LeadStatus, LeadSource, Activity, TaskItem } from '@/app/api/types';
import { getOrgMembers, orgCan, PERMISSION, type OrgMemberDto } from '@/app/api/organizations';
import { LeadHistory } from './leads/components/LeadHistory';
import { useOrg } from '@/app/contexts/OrgContext';
import { useDocumentTitle } from '@/app/hooks/useDocumentTitle';
import { useMotionPreference } from '@/app/hooks/useMotionPreference';
import { Button } from '@/app/components/ui/button';
import {
  AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent,
  AlertDialogDescription, AlertDialogFooter, AlertDialogHeader, AlertDialogTitle,
} from '@/app/components/ui/alert-dialog';
import {
  Select, SelectContent, SelectItem, SelectTrigger, SelectValue,
} from '@/app/components/ui/select';
import { cn } from '@/app/components/ui/utils';
import { DerivedStatusBadge } from './leads/components/DerivedStatusBadge';
import PageHero, { heroPrimary, heroSecondary } from '@/app/components/PageHero';
import { PrivacyRequestLink } from '@/app/components/privacy/PrivacyRequestLink';
import { QuickLogPopover } from './leads/components/QuickLogPopover';
import { LeadPipelineTracker } from './leads/components/LeadPipelineTracker';
import { ContractPanel } from './contracts/ContractPanel';
import { isReadyToConvert, parsePipeline, serializePipeline, type LeadPipeline } from './leads/leadPipeline';
import { useLeadStatusSync } from './leads/useLeadStatusSync';
import type { StatusDrift, SuggestReason } from './leads/leadStatusSync';
import { StatusSyncStrip } from './leads/components/StatusSyncStrip';
import { AddLeadDialog } from './leads/AddLeadDialog';
import { leadEditForm, useFreshLeadOnOpen } from './leads/useFreshLeadOnOpen';
import { FALLBACK_STATUSES, FALLBACK_SOURCES, LIFECYCLE_STAGES, EMPTY_LEAD_FORM } from './leads/config';
import { isValidGuid } from './leads/utils';
import { loadLeadAssignments, setLeadAssignment } from './leads/leadAssignmentStore';
import type { LeadForm } from './leads/types';
import { InlineField } from './leads/detail/InlineField';
import { ContactPersonDetails, EstablishmentDetails } from './leads/detail/EstablishmentCards';
import {
  establishmentAddress, establishmentMapUrl, establishmentSummary, establishmentTypeOption, isEstablishment, leadKindOf,
  leadReachEmail, leadReachPhone, websiteHref, websiteLabel,
} from '@/app/lib/leadKinds';
import { leadFormProblem, leadProfilePayload } from './leads/leadFormPayload';
import { ActivityTimeline } from './leads/detail/ActivityTimeline';
import { withActivity } from '@/app/components/RecordActivity';
import { MentionTextarea, useWorkspacePeople } from '@/app/components/MentionTextarea';
import { activityTime, isOurResponse, type ActivityFactsPayload } from '@/app/lib/activityFacts';
import { ScoreGauge } from './leads/detail/ScoreGauge';
import { SalesTrackerCard } from './leads/detail/SalesTrackerCard';
import { ReferralCard } from './leads/detail/ReferralCard';
import { MeetingRequestsCard } from './leads/detail/MeetingRequestsCard';
import RelationshipsCard from '@/app/components/RelationshipsCard';
import { PersonMembershipCard } from '@/app/components/MembershipLinks';
import AiNextActionCard from '@/app/components/AiNextActionCard';
import SaveLeadAsContactDialog from '@/app/components/SaveLeadAsContactDialog';
import CustomFieldsCard from '@/app/components/CustomFieldsCard';
import RecordTagsEditor from '@/app/components/flex/RecordTagsEditor';
import AttachmentsCard from '@/app/components/AttachmentsCard';
import { Confetti } from '@/app/components/Confetti';
import EmailComposerDialog from '@/app/components/EmailComposerDialog';
import { usePageLoading } from '@/app/components/LoadingOverlay';
import { WriteOnly } from '@/app/components/WriteOnly';
import { currentDateLocale } from '@/app/i18n/current';
import { useT } from '@/app/i18n';
import { LANGUAGE_NAMES, type Language } from '@/app/i18n/languages';
import { LeadLanguageField } from './leads/detail/LeadLanguageField';
import { leadLanguage, useWorkspaceLeadLanguage } from './leads/leadLanguage';

type Tab = 'activity' | 'tasks' | 'notes';

/** One easing for the page: a quick start that settles, so motion reads as arrival, not travel. */
const EASE = [0.16, 1, 0.3, 1] as const;

const STATUS_GRADIENTS: Record<string, string> = {
  New: 'from-blue-500 via-indigo-500 to-cyan-400',
  Contacted: 'from-amber-500 via-orange-500 to-rose-400',
  Qualified: 'from-emerald-500 via-teal-500 to-cyan-400',
  Lost: 'from-slate-500 via-slate-400 to-slate-300',
};

function initialsOf(name: string): string {
  return name.split(' ').map((n) => n[0]).slice(0, 2).join('').toUpperCase();
}

function formatRelative(iso?: string): string | null {
  if (!iso) return null;
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return null;
  const now = Date.now();
  const diff = now - d.getTime();
  const minutes = Math.floor(diff / 60_000);
  if (minutes < 1) return 'just now';
  if (minutes < 60) return `${minutes}m ago`;
  const hours = Math.floor(minutes / 60);
  if (hours < 24) return `${hours}h ago`;
  const days = Math.floor(hours / 24);
  if (days < 7) return `${days}d ago`;
  return d.toLocaleDateString(currentDateLocale(), { month: 'short', day: 'numeric', year: 'numeric' });
}

function formatFull(iso?: string): string | null {
  if (!iso) return null;
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return null;
  return d.toLocaleString(currentDateLocale(), { month: 'short', day: 'numeric', year: 'numeric', hour: 'numeric', minute: '2-digit' });
}

/** A due date is overdue when it's in the past (used to flag open tasks). */
function isOverdue(iso?: string): boolean {
  if (!iso) return false;
  const t = Date.parse(iso);
  return !Number.isNaN(t) && t < Date.now();
}

const OUTREACH_ACTIVITY_TYPES = new Set(['call', 'email', 'meeting']);

/** The referrer fields of a saved lead, so a merge can take them even when they were cleared. */
function pickReferral(lead: Lead): Pick<Lead, 'referredByContactId' | 'referredByContactName'> {
  return { referredByContactId: lead.referredByContactId, referredByContactName: lead.referredByContactName };
}

export default function LeadDetailPage() {
  const { id } = useParams<{ id: string }>();
  const navigate = useNavigate();
  const location = useLocation();
  const { currentOrgId, currentOrg, isReadOnly: viewOnly } = useOrg();
  // Working a lead takes records.edit: finance, the front desk and read-only members see it.
  const isReadOnly = viewOnly || !orgCan(currentOrg, PERMISSION.EditRecords);
  // The language the lead reads, for the email composer to open in.
  const workspaceLanguage = useWorkspaceLeadLanguage();
  // Less motion when the OS or Settings asks for it: things appear instead of moving.
  const reduce = useMotionPreference();
  const rise = (delay = 0) => (reduce
    ? { initial: false as const }
    : { initial: { opacity: 0, y: 12 }, animate: { opacity: 1, y: 0 }, transition: { duration: 0.45, ease: EASE, delay } });
  // Sidebar cards arrive one after another, from the right.
  const card = (index: number) => (reduce
    ? { initial: false as const }
    : { initial: { opacity: 0, x: 18 }, animate: { opacity: 1, x: 0 }, transition: { duration: 0.4, ease: EASE, delay: 0.16 + index * 0.06 } });

  // When the user arrives from the leads list, Leads.tsx stashes the source
  // URL (including filters/sort) here so Back / breadcrumb can return there
  // intact. Direct deep-links won't have it; fall back to the bare list.
  const backUrl = (location.state as { from?: string } | null)?.from ?? '/leads';

  // Core data
  const [lead, setLead] = useState<Lead | null>(null);
  useDocumentTitle(lead?.name, 'Leads');
  const [loading, setLoading] = useState(true);
  usePageLoading(loading);
  const [notFound, setNotFound] = useState(false);
  const [companies, setCompanies] = useState<Company[]>([]);
  const [contacts, setContacts] = useState<Contact[]>([]);
  const [statuses, setStatuses] = useState<LeadStatus[]>([]);
  // Auto status sync must not run against FALLBACK_STATUSES while the org's real
  // list is still in flight — it could write a status this org does not have.
  const [statusesLoaded, setStatusesLoaded] = useState(false);
  // "Not loaded" has two causes and only one of them ever resolves. An org with
  // no statuses configured (or a failing request) leaves the gate shut forever,
  // and every pipeline edit then skipped the status write in total silence —
  // which reads as the whole feature being broken. Tracked separately so the UI
  // can say which of the two it is.
  const [statusesUnavailable, setStatusesUnavailable] = useState(false);
  const [sources, setSources] = useState<LeadSource[]>([]);
  const [activities, setActivities] = useState<Activity[]>([]);
  const [tasks, setTasks] = useState<TaskItem[]>([]);
  const [orgMembers, setOrgMembers] = useState<OrgMemberDto[]>([]);

  // UI
  const { t } = useT();
  const [tab, setTab] = useState<Tab>('activity');
  // Moves when a change the lead's own fields do not show is saved (its owner), so the
  // History card reads the trail again after the server wrote the line.
  const [historyTick, setHistoryTick] = useState(0);
  const [deleteOpen, setDeleteOpen] = useState(false);
  const [deleting, setDeleting] = useState(false);
  // "Convert this lead now?", asked once the signature and the deposit are both recorded.
  const [convertAskOpen, setConvertAskOpen] = useState(false);
  // "Undo this conversion?", for a lead converted too early or by mistake.
  const [undoOpen, setUndoOpen] = useState(false);
  const [undoing, setUndoing] = useState(false);

  // Full "Edit lead" dialog — reuses the same multi-step editor as the leads
  // list so every field (incl. Referred by) can be edited from this page.
  const [editOpen, setEditOpen] = useState(false);
  const [emailOpen, setEmailOpen] = useState(false);
  const [saveContactOpen, setSaveContactOpen] = useState(false);
  const [editForm, setEditForm] = useState<LeadForm>(EMPTY_LEAD_FORM);
  const [savingEdit, setSavingEdit] = useState(false);

  // Transient "copied!" feedback for the contact quick-copy buttons.
  const [copiedField, setCopiedField] = useState<string | null>(null);

  // Quick-log + email composer + task input
  const [noteDraft, setNoteDraft] = useState('');
  const people = useWorkspacePeople();
  const [savingNote, setSavingNote] = useState(false);
  const [emailSubject, setEmailSubject] = useState('');
  const [emailBody, setEmailBody] = useState('');
  const [sendingEmail, setSendingEmail] = useState(false);
  const [newTaskTitle, setNewTaskTitle] = useState('');
  const [newTaskDue, setNewTaskDue] = useState('');
  const [creatingTask, setCreatingTask] = useState(false);
  // The task just ticked off, so its box can throw a little confetti.
  const [taskBurst, setTaskBurst] = useState<{ id: string; at: number } | null>(null);

  // ----- Initial load -----
  // Each id-keyed effect uses a `cancelled` flag so a quick A → B navigation
  // can't let A's response stomp B's data. State for the previous lead is
  // also reset eagerly so the page never briefly mixes A's lead with B's tasks.
  useEffect(() => {
    if (!id) return;
    setLoading(true);
    setNotFound(false);
    setLead(null);
    setActivities([]);
    setTasks([]);
    let cancelled = false;
    (async () => {
      try {
        const found = await getLeadById(id);
        if (cancelled) return;
        if (!found) {
          setNotFound(true);
        } else {
          // An owner saved only in this browser, from before owners were shared.
          const ownerId = found.assignedToId || loadLeadAssignments()[found.id];
          setLead({ ...found, assignedToId: ownerId || undefined });
        }
      } catch {
        if (!cancelled) setNotFound(true);
      } finally {
        if (!cancelled) setLoading(false);
      }
    })();
    return () => { cancelled = true; };
  }, [id]);

  // Static lookup data (don't block first paint of lead detail).
  useEffect(() => {
    let cancelled = false;
    getCompanies().then((v) => { if (!cancelled) setCompanies(v); }).catch(() => { if (!cancelled) setCompanies([]); });
    getContacts().then((v) => { if (!cancelled) setContacts(v); }).catch(() => { if (!cancelled) setContacts([]); });
    getLeadStatuses()
      .then((v) => {
        if (cancelled) return;
        setStatuses(v);
        // Only open the auto-sync gate once we hold the org's OWN list. On a
        // failure or an empty result `statusOptions` falls back to
        // FALLBACK_STATUSES, which is precisely the case this gate exists to
        // keep auto-sync away from — so it stays shut.
        const ready = Array.isArray(v) && v.length > 0;
        setStatusesLoaded(ready);
        setStatusesUnavailable(!ready);
      })
      .catch(() => {
        if (!cancelled) { setStatuses([]); setStatusesLoaded(false); setStatusesUnavailable(true); }
      });
    getLeadSources().then((v) => { if (!cancelled) setSources(v); }).catch(() => { if (!cancelled) setSources([]); });
    return () => { cancelled = true; };
  }, []);
  useEffect(() => {
    if (!currentOrgId) { setOrgMembers([]); return; }
    let cancelled = false;
    getOrgMembers(currentOrgId)
      .then((v) => { if (!cancelled) setOrgMembers(v); })
      .catch(() => { if (!cancelled) setOrgMembers([]); });
    return () => { cancelled = true; };
  }, [currentOrgId]);

  // Activities + tasks for the current lead, with the same cancellation pattern.
  useEffect(() => {
    if (!id) return;
    let cancelled = false;
    getActivitiesByLead(id)
      .then((v) => { if (!cancelled) setActivities(v); })
      .catch(() => { if (!cancelled) setActivities([]); });
    getTasksByLead(id)
      .then((v) => { if (!cancelled) setTasks(v); })
      .catch(() => { if (!cancelled) setTasks([]); });
    return () => { cancelled = true; };
  }, [id]);

  // ----- Derived -----
  const statusOptions = useMemo(
    () => (statuses.length > 0 ? statuses.map((s) => ({ id: s.id, name: s.name })) : FALLBACK_STATUSES.map((n) => ({ id: n, name: n }))),
    [statuses],
  );
  const sourceOptions = useMemo(
    () => (sources.length > 0 ? sources : FALLBACK_SOURCES.map((n) => ({ id: n, name: n, organizationId: '', displayOrder: 0 }))),
    [sources],
  );
  const company = useMemo(() => companies.find((c) => c.id === lead?.companyId) ?? null, [companies, lead?.companyId]);
  const assignee = useMemo(
    () => (lead?.assignedToId ? orgMembers.find((m) => m.userId === lead.assignedToId) ?? null : null),
    [orgMembers, lead?.assignedToId],
  );
  const referredContact = useMemo(
    () => (lead?.referredByContactId ? contacts.find((c) => c.id === lead.referredByContactId) ?? null : null),
    [contacts, lead?.referredByContactId],
  );
  const referredByName = referredContact?.name ?? lead?.referredByContactName ?? null;

  // Tasks ordered for action: open tasks first (soonest due first, undated
  // last), completed tasks sink to the bottom.
  const sortedTasks = useMemo(() => {
    const doneRank = (t: TaskItem) => (t.status === 'completed' ? 1 : 0);
    return [...tasks].sort((a, b) => {
      if (doneRank(a) !== doneRank(b)) return doneRank(a) - doneRank(b);
      const ad = a.dueDateUtc ? Date.parse(a.dueDateUtc) : Number.POSITIVE_INFINITY;
      const bd = b.dueDateUtc ? Date.parse(b.dueDateUtc) : Number.POSITIVE_INFINITY;
      return ad - bd;
    });
  }, [tasks]);
  // The single most urgent open task — surfaced as the "Next step".
  const nextTask = useMemo(
    () => sortedTasks.find((t) => t.status !== 'completed') ?? null,
    [sortedTasks],
  );

  const gradient = lead && (lead.isConverted ? 'from-emerald-600 via-teal-500 to-cyan-400' : STATUS_GRADIENTS[lead.status] || 'from-slate-500 via-slate-400 to-slate-300');

  // ----- Write actions -----

  /**
   * Save one or more fields. Wraps updateLead, handles the GUID-only
   * leadStatusId/leadSourceId trap, and emits an optional system activity.
   */
  const patchLead = useCallback(async (patch: Record<string, unknown>, log?: { subject: string; body?: string }): Promise<boolean> => {
    if (!lead) return false;
    try {
      const updated = await updateLead(lead.id, patch);
      if (!updated) {
        toast.error('Failed to save');
        return false;
      }
      setLead((prev) => (prev ? {
        ...prev,
        ...updated,
        assignedToId: updated.assignedToId ?? prev.assignedToId,
      } : prev));
      if (log) {
        createActivity({ type: 'system', subject: log.subject, body: log.body, leadId: lead.id })
          .then((a) => a && setActivities((prev) => [a, ...prev]))
          .catch(() => { /* non-fatal */ });
      }
      return true;
    } catch (err) {
      console.error('updateLead failed', err);
      toast.error(err instanceof ApiError && err.message ? err.message : 'Failed to save');
      return false;
    }
  }, [lead]);

  // Structured 5-phase lifecycle (outreach → meeting → contract → signature →
  // deposit), persisted as JSON on the lead so the whole org shares one view.
  const pipeline = useMemo<LeadPipeline>(() => parsePipeline(lead?.pipelineState), [lead?.pipelineState]);

  // Keeps lead.status honest as the pipeline advances.
  const statusSync = useLeadStatusSync({
    statusOptions: useMemo(
      () => statusOptions.map((s) => ({
        id: s.id,
        name: s.name,
        displayOrder: statuses.find((x) => x.id === s.id)?.displayOrder,
      })),
      [statusOptions, statuses],
    ),
    statusesLoaded,
    statusesUnavailable,
  });

  // Memoised so the strip does not re-read localStorage on every render.
  const statusSyncView = useMemo<{
    drift: StatusDrift | null;
    reasons: SuggestReason[] | undefined;
  }>(() => {
    if (!lead) return { drift: null, reasons: undefined };
    const p = statusSync.plan(lead, pipeline);
    return {
      drift: statusSync.drift(lead, pipeline),
      reasons: p.kind === 'suggest' ? p.reasons : undefined,
    };
  }, [lead, pipeline, statusSync]);

  // A workspace can ask that a lead be signed and paid before it is converted (Settings ›
  // Team). The server is the one that refuses; this only says so before the click.
  const convertNeedsDeposit = currentOrg?.convertNeedsDeposit === true;
  const convertBlocked = convertNeedsDeposit && !isReadyToConvert(pipeline);

  /**
   * After the server kept a pipeline change: once the signature and the deposit are both
   * recorded on a lead that had not got that far, ask whether to convert it now. Asked on
   * the saved lead, not on the click, so a save the server refused asks nothing.
   */
  const askToConvertIfReady = useCallback((before: string | null | undefined, saved: Lead) => {
    if (saved.isConverted) return;
    if (isReadyToConvert(parsePipeline(before))) return;
    if (isReadyToConvert(parsePipeline(saved.pipelineState))) setConvertAskOpen(true);
  }, []);

  const savePipeline = useCallback(
    (next: LeadPipeline, log?: { subject: string; body?: string }) => {
      if (!lead) return;
      const json = serializePipeline(next);
      // Snapshot for rollback: without this a rejected PUT leaves the tracker
      // rendering a phase the server refused, and the next click builds its
      // patch from that phantom base.
      const prevPipelineState = lead.pipelineState;
      const prevStatus = lead.status;
      const prevStatusId = lead.leadStatusId;

      // Optimistic so the tracker reflects the choice instantly.
      setLead((prev) => (prev ? { ...prev, pipelineState: json } : prev));

      void statusSync
        .save(lead, next, {
          log,
          onApplied: (updated) => {
            setLead((prev) => (prev ? {
              ...prev,
              ...updated,
              assignedToId: updated.assignedToId ?? prev.assignedToId,
            } : prev));
            askToConvertIfReady(prevPipelineState, updated);
          },
        })
        .then((outcome) => {
          if (outcome.stale) return;
          if (!outcome.ok) {
            setLead((prev) => (prev ? {
              ...prev,
              pipelineState: prevPipelineState,
              status: prevStatus,
              leadStatusId: prevStatusId,
            } : prev));
            return;
          }
          // Refresh the timeline whenever an activity was written — that is any
          // edit carrying a `log`, not just one that moved the status. Gating on
          // 'apply' alone hid the pipeline-edit entry until a reload.
          if (log || outcome.plan.kind === 'apply') {
            getActivitiesByLead(lead.id).then(setActivities).catch(() => { /* non-fatal */ });
          }
        });
    },
    // `statusSync` is stable via useMemo; listing it keeps the closure honest.
    [lead, statusSync, askToConvertIfReady],
  );

  /**
   * Re-reads the lead after something on the server moved it, so the tracker and
   * the status badge show what the server now holds, and the timeline gets the
   * entry the server wrote explaining the move.
   */
  const refreshLead = useCallback(() => {
    if (!lead) return;
    const leadId = lead.id;
    void getLeadById(leadId)
      .then((fresh) => {
        if (!fresh) return;
        setLead((prev) => (prev && prev.id === leadId ? {
          ...prev,
          ...fresh,
          assignedToId: fresh.assignedToId ?? prev.assignedToId,
        } : prev));
      })
      .catch(() => { /* the page keeps what it has */ });
    getActivitiesByLead(leadId).then(setActivities).catch(() => { /* non-fatal */ });
  }, [lead]);

  /**
   * Writes a status the PIPELINE derived — never one a person typed.
   *
   * The only caller is the drift strip's "bring it in line" action, which accepts
   * what the tracker already says rather than choosing something. There is no
   * longer any path by which a person picks a status directly: every route goes
   * through a pipeline step, so the badge and the tracker cannot disagree.
   */
  const applyDerivedStatus = async (status: string) => {
    if (!lead) return;
    const opt = statusOptions.find((s) => s.name === status);
    const patch: Record<string, unknown> = { status };
    if (opt && isValidGuid(opt.id)) patch.leadStatusId = opt.id;
    await patchLead(patch, {
      subject: `Status brought in line with the pipeline: ${status}`,
      body: `From "${lead.status}" to "${status}"`,
    });
  };

  const setSource = async (source: string) => {
    if (!lead) return;
    const opt = sourceOptions.find((s) => s.name === source);
    const patch: Record<string, unknown> = { source };
    if (opt && isValidGuid(opt.id)) patch.leadSourceId = opt.id;
    await patchLead(patch, { subject: 'Source updated', body: `Now ${source}` });
  };

  const setLifecycle = (stage: string) =>
    patchLead({ lifecycleStage: stage }, { subject: 'Lifecycle stage updated', body: stage });

  const setAssignment = (userId: string) => {
    if (!lead) return;
    const next = userId || undefined;
    const m = orgMembers.find((x) => x.userId === userId);
    // Persist server-side so the whole org sees the same owner. The local store
    // is kept as a demo-mode / offline fallback and mirrors the optimistic state.
    setLeadAssignment(lead.id, next);
    setLead((prev) => (prev ? { ...prev, assignedToId: next } : prev));
    assignLead(lead.id, next ?? null)
      .then((updated) => {
        if (!updated) toast.error('Failed to save assignment');
        else setHistoryTick((n) => n + 1);
      })
      .catch(() => toast.error('Failed to save assignment'));
    createActivity({ type: 'system', subject: m ? `Assigned to ${m.name}` : 'Unassigned', leadId: lead.id })
      .then((a) => a && setActivities((prev) => [a, ...prev]))
      .catch(() => { /* non-fatal */ });
    toast.success(m ? `Assigned to ${m.name}` : 'Unassigned');
  };

  const setCompanyId = (companyId: string | '') => {
    // Null takes the company off. Left out, as it was, the timeline said "Company
    // cleared" while the company, and its score points, stayed.
    const next = companyId ? companyId : null;
    const c = companies.find((x) => x.id === companyId);
    return patchLead({ companyId: next }, { subject: c ? `Linked to ${c.name}` : 'Company cleared' });
  };

  // Inline-edit savers for text fields — return boolean for InlineField.
  const saveName = (v: string) => patchLead({ name: v }, { subject: 'Name updated' });
  const saveEmail = (v: string) => patchLead({ email: v }, { subject: 'Email updated' });
  // Emptied, the phone and description are sent as null, which takes them off: an empty
  // phone was refused as not a phone number.
  const savePhone = (v: string) => patchLead({ phone: v.trim() || null }, { subject: 'Phone updated' });
  const saveLanguage = (language: Language) => patchLead({ language }, { subject: `Communication language: ${LANGUAGE_NAMES[language]}` });
  const saveDescription = (v: string) => patchLead({ description: v.trim() || null }, { subject: 'Description updated' });
  const saveScore = async (v: string): Promise<boolean> => {
    const n = parseInt(v, 10);
    if (Number.isNaN(n) || n < 0 || n > 100) {
      toast.error('Score must be 0–100');
      return false;
    }
    return patchLead({ leadScore: n }, { subject: `Score set to ${n}` });
  };

  // Logging an outreach touch (call/email/meeting) advances "Last contacted"
  // so the hero metric reflects reality. Optimistic locally; the PUT is
  // best-effort (kept for the session even if it fails). It moves to when the
  // touch happened, never back: a call logged late for this morning does not
  // undo the one made since, as on the server.
  const bumpLastContacted = async (happenedAt?: string) => {
    if (!lead) return;
    const at = happenedAt ? Date.parse(happenedAt) : Date.now();
    const last = lead.lastContactedAt ? Date.parse(lead.lastContactedAt) : NaN;
    if (!Number.isNaN(last) && last >= at) return;
    const when = new Date(Math.min(at, Date.now())).toISOString();
    setLead((prev) => (prev ? { ...prev, lastContactedAt: when } : prev));
    try {
      await updateLead(lead.id, { lastContactedAt: when });
    } catch {
      /* non-fatal */
    }
  };

  const copyToClipboard = async (text: string, label: string) => {
    try {
      await navigator.clipboard.writeText(text);
      setCopiedField(label);
      toast.success(`${label} copied`);
      window.setTimeout(() => setCopiedField((c) => (c === label ? null : c)), 1500);
    } catch {
      toast.error('Copy failed');
    }
  };

  // Quick-log via popover (from card) — also used by the inline note + email flows.
  const logActivity = async (params: { type: string; subject?: string; body: string } & ActivityFactsPayload) => {
    if (!lead) return;
    const a = await createActivity({ ...params, leadId: lead.id });
    if (a) setActivities((prev) => withActivity(prev, a));
    // An email they sent, or their call nobody picked up, is not us getting back to them.
    if (OUTREACH_ACTIVITY_TYPES.has(params.type) && isOurResponse(params.type, params.direction, params.outcome)) {
      void bumpLastContacted(a ? activityTime(a) : params.occurredAtUtc);
    }
  };

  const handleAddNote = async () => {
    if (!lead || !noteDraft.trim() || savingNote) return;
    setSavingNote(true);
    try {
      const a = await createActivity({ type: 'note', body: noteDraft.trim(), leadId: lead.id });
      if (a) {
        setActivities((prev) => [a, ...prev]);
        setNoteDraft('');
        toast.success('Note added');
      } else {
        toast.error('Failed to add note');
      }
    } finally {
      setSavingNote(false);
    }
  };

  const handleSendEmail = async () => {
    const to = lead ? leadReachEmail(lead) : undefined;
    if (!lead || !to) { toast.error('Lead has no email address'); return; }
    if (!emailBody.trim() || sendingEmail) return;
    setSendingEmail(true);
    try {
      const a = await createActivity({
        type: 'email',
        subject: emailSubject.trim() || `Email to ${lead.name}`,
        body: emailBody.trim(),
        leadId: lead.id,
      });
      if (a) setActivities((prev) => [a, ...prev]);
      void bumpLastContacted();
      const mailto = `mailto:${encodeURIComponent(to)}?subject=${encodeURIComponent(emailSubject)}&body=${encodeURIComponent(emailBody)}`;
      window.location.href = mailto;
      setEmailSubject('');
      setEmailBody('');
      toast.success('Email logged and composer opened');
    } finally {
      setSendingEmail(false);
    }
  };

  const handleAddTask = async () => {
    if (!lead || !newTaskTitle.trim() || creatingTask) return;
    setCreatingTask(true);
    try {
      const t = await createTask({
        title: newTaskTitle.trim(),
        leadId: lead.id,
        dueDateUtc: newTaskDue ? new Date(newTaskDue).toISOString() : undefined,
        status: 'todo',
        priority: 'medium',
      });
      if (t) {
        setTasks((prev) => [t, ...prev]);
        setNewTaskTitle('');
        setNewTaskDue('');
        createActivity({ type: 'system', subject: 'Task created', body: t.title, leadId: lead.id })
          .then((a) => a && setActivities((prev) => [a, ...prev])).catch(() => {});
        toast.success('Task created');
      } else {
        toast.error('Failed to create task');
      }
    } finally {
      setCreatingTask(false);
    }
  };

  const toggleTask = async (task: TaskItem) => {
    const nextStatus = task.status === 'completed' ? 'todo' : 'completed';
    if (nextStatus === 'completed') setTaskBurst({ id: task.id, at: Date.now() });
    const updated = await updateTask(task.id, { status: nextStatus, completed: nextStatus === 'completed' });
    if (updated) {
      setTasks((prev) => prev.map((t) => (t.id === task.id ? updated : t)));
      createActivity({
        type: 'system',
        subject: nextStatus === 'completed' ? 'Task completed' : 'Task reopened',
        body: task.title,
        leadId: lead?.id,
      }).catch(() => {});
    }
  };

  const handleDeleteTask = async (task: TaskItem) => {
    const snapshot = tasks;
    setTasks((prev) => prev.filter((t) => t.id !== task.id)); // optimistic
    const ok = await deleteTask(task.id);
    if (ok) {
      toast.success('Task deleted');
      createActivity({ type: 'system', subject: 'Task deleted', body: task.title, leadId: lead?.id }).catch(() => {});
    } else {
      setTasks(snapshot); // revert
      toast.error('Failed to delete task');
    }
  };

  const handleDelete = async () => {
    if (!lead || deleting) return;
    setDeleting(true);
    try {
      const ok = await deleteLead(lead.id);
      if (ok) {
        toast.success('Lead deleted');
        navigate(backUrl);
      } else {
        toast.error('Failed to delete lead');
      }
    } finally {
      setDeleting(false);
      setDeleteOpen(false);
    }
  };

  /**
   * Undoes the conversion: the lead is open again. The contact and the deal it became
   * stay, so nothing is lost by a second thought; the dialog says so before the click.
   */
  const handleUndoConversion = async () => {
    if (!lead || undoing) return;
    const leadId = lead.id;
    setUndoing(true);
    try {
      const updated = await unconvertLead(leadId);
      if (!updated) {
        toast.error(t('leadConversion.undo.failed'));
        return;
      }
      setLead((prev) => (prev && prev.id === leadId ? {
        ...prev,
        ...updated,
        // Said outright: an answer that left out what is now empty would, merged over
        // the lead on screen, keep it converted and keep the way to its deal.
        isConverted: false,
        convertedAtUtc: undefined,
        convertedToDealId: undefined,
        assignedToId: updated.assignedToId ?? prev.assignedToId,
      } : prev));
      setHistoryTick((n) => n + 1);
      toast.success(t('leadConversion.undo.done', { name: updated.name }));
    } catch (err) {
      if (err instanceof ApiError && err.code === 'Lead.NotConverted') {
        // Undone meanwhile, in another tab or by a colleague: show it as it is now.
        toast.info(t('leadConversion.undo.notConverted'));
        refreshLead();
      } else {
        // The server's own words are English only; the reason is logged for us.
        console.error(err);
        toast.error(t('leadConversion.undo.failed'));
      }
    } finally {
      setUndoing(false);
      setUndoOpen(false);
    }
  };

  /** Records who referred this lead for the whole team, and notes the change on its timeline. */
  const saveReferral = useCallback(async (contactId: string | null): Promise<boolean> => {
    if (!lead) return false;
    const before = lead.referredByContactName ?? contacts.find((c) => c.id === lead.referredByContactId)?.name;
    try {
      const updated = await setLeadReferral(lead.id, contactId);
      if (!updated) {
        toast.error('The referrer was not saved.');
        return false;
      }
      setLead((prev) => (prev ? { ...prev, ...pickReferral(updated) } : prev));
      const name = updated.referredByContactName ?? contacts.find((c) => c.id === contactId)?.name ?? 'the contact';
      const subject = contactId ? `Referred by ${name}` : 'Referrer removed';
      toast.success(contactId ? `${name} is saved as the referrer.` : 'Referrer removed.');
      createActivity({ type: 'system', subject, body: before ? `Was ${before}` : undefined, leadId: lead.id })
        .then((a) => a && setActivities((prev) => [a, ...prev]))
        .catch(() => { /* non-fatal */ });
      return true;
    } catch (err) {
      toast.error(err instanceof ApiError && err.message ? err.message : 'The referrer was not saved.');
      return false;
    }
  }, [lead, contacts]);

  /** Notes a relationship change (spouse, family) on the lead's timeline. */
  const noteRelationship = useCallback((summary: string) => {
    if (!lead) return;
    createActivity({ type: 'system', subject: summary, leadId: lead.id })
      .then((a) => a && setActivities((prev) => [a, ...prev]))
      .catch(() => { /* non-fatal */ });
  }, [lead]);

  // Open the full multi-step editor, prefilled from the current lead. Mirrors
  // the leads list's openEdit so the two stay behaviourally identical.
  const openEdit = useCallback(() => {
    if (!lead) return;
    setEditForm(leadEditForm(lead, sourceOptions, statusOptions));
    setEditOpen(true);
  }, [lead, sourceOptions, statusOptions]);

  // The editor's save is checked against the version it opened with, and this page's
  // own assignments, referrers and logged calls give the lead new versions it does not
  // read back. So the editor starts from the lead as it is now (see useFreshLeadOnOpen):
  // the fresh copy goes into the form, with its version, while nothing has been typed,
  // and the page shows it either way.
  const formOfLead = useCallback(
    (l: Lead) => leadEditForm(l, sourceOptions, statusOptions),
    [sourceOptions, statusOptions],
  );
  const showFreshLead = useCallback((fresh: Lead) => {
    setLead((prev) => (prev && prev.id === fresh.id ? { ...prev, ...fresh, assignedToId: fresh.assignedToId ?? prev.assignedToId } : prev));
  }, []);
  useFreshLeadOnOpen(
    editOpen ? lead?.id : undefined,
    lead ? formOfLead(lead) : null,
    setEditForm,
    formOfLead,
    showFreshLead,
  );

  const handleEditSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!lead) return;
    const problem = leadFormProblem(editForm);
    if (problem) {
      toast.error(editForm.kind === 'establishment' ? problem : messages.validation.nameAndEmailRequired);
      return;
    }
    setSavingEdit(true);
    try {
      // Only send leadSourceId/leadStatusId when they're real GUIDs (fallback
      // option ids are plain strings the backend would reject).
      const validLeadSourceId = isValidGuid(editForm.leadSourceId) ? editForm.leadSourceId : undefined;
      const validLeadStatusId = isValidGuid(editForm.leadStatusId) ? editForm.leadStatusId : undefined;
      const parsedScore = editForm.leadScore ? parseInt(editForm.leadScore, 10) : undefined;
      const validLeadScore = parsedScore !== undefined && !Number.isNaN(parsedScore) && parsedScore >= 0 && parsedScore <= 100 ? parsedScore : undefined;

      const updated = await updateLead(lead.id, {
        // The kind and its own fields: an establishment's address and contact person.
        ...leadProfilePayload(editForm, 'update', leadKindOf(lead)),
        name: editForm.name.trim(),
        email: editForm.email.trim(),
        // An emptied field is sent as null, which takes it off; left out, it was kept.
        phone: editForm.phone.trim() || null,
        companyId: editForm.companyId || null,
        source: editForm.source || undefined,
        status: editForm.status,
        leadSourceId: validLeadSourceId,
        leadStatusId: validLeadStatusId,
        leadScore: validLeadScore,
        description: editForm.description.trim() || null,
        lifecycleStage: editForm.lifecycleStage || null,
        // The editor sends back every field it shows, so the save is refused, rather
        // than written over, when someone saved the lead after the copy its fields came
        // from was read (this page's, or the fresher one the editor read as it opened).
        version: editForm.version || undefined,
      });
      if (!updated) {
        toast.error(messages.errors.generic);
        return;
      }
      // The referrer has its own endpoint: it can change on a converted lead too. Sent
      // when it was changed from the referrer of the copy the fields came from.
      const referredByContactId = editForm.referredByContactId || null;
      const withReferral = referredByContactId !== (editForm.referredByContactIdAsRead || null)
        ? await setLeadReferral(lead.id, referredByContactId) ?? updated
        : updated;
      setLead((prev) => (prev ? { ...prev, ...updated, ...pickReferral(withReferral), assignedToId: prev.assignedToId } : prev));
      createActivity({ type: 'system', subject: 'Lead details updated', leadId: lead.id })
        .then((a) => a && setActivities((prev) => [a, ...prev]))
        .catch(() => { /* non-fatal */ });
      toast.success(messages.success.leadUpdated);
      setEditOpen(false);
    } catch (err) {
      if (isEditConflict(err)) {
        // Reload closes the editor and brings the latest copy in; editing again starts from it.
        showEditConflict(err.message, () => {
          setEditOpen(false);
          refreshLead();
        });
      } else {
        // The server's reason when it gave one — e.g. another open lead already has this email.
        toast.error(err instanceof ApiError && err.message ? err.message : messages.errors.generic);
      }
    } finally {
      setSavingEdit(false);
    }
  };

  // Keyboard shortcut: `e` opens the full editor (ignored while typing in a
  // field or when a dialog is already open), matching the leads list's `n`/`/`.
  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.metaKey || e.ctrlKey || e.altKey) return;
      const t = e.target as HTMLElement | null;
      const typing = !!t && (t.tagName === 'INPUT' || t.tagName === 'TEXTAREA' || t.isContentEditable);
      if (typing) return;
      if (e.key.toLowerCase() === 'e' && !editOpen && !deleteOpen) {
        e.preventDefault();
        openEdit();
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [openEdit, editOpen, deleteOpen]);

  // ----- Render -----

  if (loading) {
    return (
      <div className="min-h-screen flex flex-col bg-gradient-subtle">
        <AppHeader />
        <main id={MAIN_CONTENT_ID} className="flex-1 w-full px-[var(--page-padding)] py-[var(--main-block-padding-y)]" tabIndex={-1}>
          <RecordSkeleton />
        </main>
      </div>
    );
  }


  if (notFound || !lead) {
    return (
      <div className="min-h-screen flex flex-col bg-gradient-subtle">
        <AppHeader />
        <PageTransition>
          <main id={MAIN_CONTENT_ID} className="flex-1 w-full flex items-center justify-center px-[var(--page-padding)] py-[var(--main-block-padding-y)]" tabIndex={-1}>
            <div className="mx-auto max-w-md text-center">
              <h1 className="text-2xl font-semibold text-slate-900">Lead not found</h1>
              <p className="mt-2 text-slate-500">It may have been deleted, or you don&apos;t have access to it.</p>
              <Button asChild className="mt-6">
                <Link to={backUrl}><ArrowLeft className="w-4 h-4 mr-2" /> Back to leads</Link>
              </Button>
            </div>
          </main>
        </PageTransition>
      </div>
    );
  }

  const noteActivities = activities.filter((a) => a.type === 'note');
  const openTaskCount = tasks.filter((t) => t.status !== 'completed').length;
  // An establishment: its type for a picture, its place and contact person in the header,
  // and its own sidebar. Reached at its own email and number, else its contact person's.
  const place = isEstablishment(lead);
  const PlaceIcon = establishmentTypeOption(lead.establishmentType)?.icon ?? Store;
  const reachEmail = leadReachEmail(lead);
  const reachPhone = leadReachPhone(lead);
  const mapUrl = place ? establishmentMapUrl(lead) : undefined;
  const site = place ? websiteHref(lead.website) : undefined;

  return (
    <div className="min-h-screen flex flex-col bg-gradient-subtle">
      <AppHeader />
      <PageTransition>
        <main id={MAIN_CONTENT_ID} className="flex-1 w-full px-[var(--page-padding)] py-[var(--main-block-padding-y)]" tabIndex={-1}>
          {/* The same header as every page: who the person is, how to reach them, the
              numbers that matter and what you can do, in one band. The panel with the
              next step stays in the main column below, beside the sidebar. */}
          <PageHero
            icon={place ? Store : UserIcon}
            tone="orange"
            noAgentSlot
            back={{ to: backUrl, label: 'Back to Leads' }}
            avatar={
              <motion.div
                className="relative shrink-0"
                initial={reduce ? false : { opacity: 0, scale: 0.8, rotate: -6 }}
                animate={{ opacity: 1, scale: 1, rotate: 0 }}
                transition={{ type: 'spring', stiffness: 320, damping: 20 }}
              >
                {/* A turning ring of colour around the initials. */}
                <span aria-hidden className="absolute -inset-1 overflow-hidden rounded-[20px]">
                  <motion.span
                    className="absolute left-1/2 top-1/2 aspect-square w-[220%] -translate-x-1/2 -translate-y-1/2 bg-[conic-gradient(from_0deg,#f97316,#ec4899,#8b5cf6,#0ea5e9,#10b981,#f97316)]"
                    animate={reduce ? undefined : { rotate: 360 }}
                    transition={{ duration: 10, repeat: Infinity, ease: 'linear' }}
                  />
                </span>
                <div
                  className={cn(
                    'relative flex h-12 w-12 items-center justify-center rounded-2xl bg-gradient-to-br text-lg font-bold text-white shadow-lg ring-2 ring-white',
                    gradient,
                  )}
                >
                  {place ? <PlaceIcon className="w-6 h-6" aria-hidden /> : initialsOf(lead.name) || <UserIcon className="w-6 h-6" />}
                </div>
                {lead.isConverted && (
                  <span
                    aria-hidden
                    className="absolute -right-1.5 -bottom-1.5 flex h-5 w-5 items-center justify-center rounded-full bg-gradient-to-br from-emerald-500 to-teal-500 text-white shadow ring-2 ring-white"
                  >
                    <CheckCircle2 className="w-3 h-3" />
                  </span>
                )}
              </motion.div>
            }
            title={lead.name}
            badges={
              <>
                {/* Read-only: the status is derived from the pipeline below, and the
                    badge carries its own cause so "why does this say Qualified?" is
                    answerable without a picker. */}
                <DerivedStatusBadge
                  status={lead.status}
                  pipeline={pipeline}
                  statusesUnavailable={statusesUnavailable}
                />
                {lead.isConverted && (
                  <span className="inline-flex items-center gap-1 rounded-full bg-gradient-to-r from-emerald-500 to-teal-500 px-2 py-0.5 text-[11px] font-bold text-white shadow-sm">
                    <CheckCircle2 className="w-3 h-3" />
                    Converted
                  </span>
                )}
                {lead.lifecycleStage && (
                  <span className="inline-flex items-center gap-1 rounded-full bg-indigo-50 px-2 py-0.5 text-[11px] font-semibold uppercase tracking-wider text-indigo-700 ring-1 ring-indigo-100">
                    {lead.lifecycleStage}
                  </span>
                )}
                {isReadOnly && (
                  <span className="inline-flex items-center gap-1 rounded-full bg-violet-50 px-2 py-0.5 text-[11px] font-semibold text-violet-800 ring-1 ring-violet-200">
                    <Eye className="w-3 h-3" />
                    View only
                  </span>
                )}
              </>
            }
            subtitle={[
              place ? establishmentSummary(lead) : company?.name,
              lead.source ? `from ${lead.source.replace(/_/g, ' ')}` : null,
            ].filter(Boolean).join(' · ') || undefined}
            actions={
              <>
                {reachPhone && (
                  <Button asChild variant="outline" className={heroSecondary}>
                    <a href={`tel:${reachPhone}`}><Phone className="h-4 w-4" /> Call</a>
                  </Button>
                )}
                {reachEmail && (isReadOnly ? (
                  <Button asChild variant="outline" className={heroSecondary}>
                    <a href={`mailto:${reachEmail}`}><Mail className="h-4 w-4" /> Email</a>
                  </Button>
                ) : (
                  <Button type="button" variant="outline" onClick={() => setEmailOpen(true)} className={heroSecondary}>
                    <Mail className="h-4 w-4" /> Email
                  </Button>
                ))}
                <PrivacyRequestLink kind="lead" id={lead.id} className={heroSecondary} />
                {/* Where the lead went: there was no way from a converted lead to its deal. */}
                {lead.isConverted && lead.convertedToContactId && (
                  <Button asChild variant="outline" className={heroSecondary}>
                    <Link to={`/contacts/${lead.convertedToContactId}`}><UserRound className="h-4 w-4" /> Contact</Link>
                  </Button>
                )}
                {lead.isConverted && lead.convertedToDealId && (
                  <Button asChild className={heroPrimary('orange')}>
                    <Link to={`/deals/${lead.convertedToDealId}`}><Handshake className="h-4 w-4" /> Open the deal</Link>
                  </Button>
                )}
                {!isReadOnly && (
                  <>
                    <QuickLogPopover
                      onSubmit={(p) => logActivity(p)}
                      trigger={
                        <Button type="button" variant="outline" className={heroSecondary}>
                          <MessageSquarePlus className="h-4 w-4" />
                          Log activity
                        </Button>
                      }
                    />
                    <Button type="button" variant="outline" onClick={openEdit} className={heroSecondary} aria-label="Edit">
                      <Pencil className="h-4 w-4" />
                      <span className="hidden md:inline">Edit</span>
                    </Button>
                    {/* An establishment's contact person becomes a contact on their own (with a name and an email). */}
                    {!place && (
                      <Button type="button" variant="outline" onClick={() => setSaveContactOpen(true)} className={heroSecondary} aria-label="Save as contact">
                        <UserPlus className="h-4 w-4" />
                        <span className="hidden 2xl:inline">Save as contact</span>
                      </Button>
                    )}
                    {!lead.isConverted && (
                      <Button
                        type="button"
                        onClick={() => navigate(`/leads?convertLeadId=${lead.id}`)}
                        disabled={convertBlocked}
                        title={convertBlocked ? t('leadConversion.notReadyHint') : undefined}
                        aria-describedby={convertBlocked ? 'lead-convert-rule' : undefined}
                        className={heroPrimary('orange')}
                      >
                        <ArrowRightCircle className="h-4 w-4" />
                        Convert
                      </Button>
                    )}
                    <WriteOnly permission={[PERMISSION.EditRecords, PERMISSION.DeleteRecords]} all>
                      <Button
                        type="button"
                        variant="outline"
                        onClick={() => setDeleteOpen(true)}
                        aria-label="Delete"
                        className={`${heroSecondary} text-red-600 hover:border-red-200 hover:bg-red-50 hover:text-red-700`}
                      >
                        <Trash2 className="h-4 w-4" />
                      </Button>
                    </WriteOnly>
                  </>
                )}
              </>
            }
            stats={[
              { label: 'Last contact', value: formatRelative(lead.lastContactedAt) ?? 'Never', icon: Clock, tone: lead.lastContactedAt ? 'amber' : 'rose', hint: formatFull(lead.lastContactedAt) ?? 'no outreach yet' },
              { label: 'Open tasks', value: openTaskCount, icon: CheckCircle2, tone: 'orange', hint: `${tasks.length} in all`, onClick: () => setTab('tasks'), actionLabel: `Open tasks, ${openTaskCount}. Show the tasks tab.` },
              { label: 'Activity', value: activities.length, icon: MessageSquarePlus, tone: 'indigo', hint: noteActivities.length ? `${noteActivities.length} notes` : 'none yet', onClick: () => setTab('activity'), actionLabel: `Activity, ${activities.length}. Show the activity tab.` },
              { label: 'Added', value: formatRelative(lead.createdAtUtc) ?? '—', icon: Calendar, tone: 'sky', hint: formatFull(lead.createdAtUtc) ?? undefined },
            ]}
          >
            {/* The score, then how to reach them and who they belong to, as coloured chips. */}
            <motion.div
              className="flex flex-wrap items-center gap-1.5"
              initial={reduce ? false : 'hidden'}
              animate="shown"
              variants={{ hidden: {}, shown: { transition: { staggerChildren: 0.05, delayChildren: 0.12 } } }}
            >
              <div className="flex shrink-0 items-center gap-2 rounded-xl border border-slate-200/80 bg-white/85 px-2 py-1 shadow-sm backdrop-blur">
                <ScoreEditor score={lead.leadScore ?? 0} onSave={saveScore} readOnly={isReadOnly} size={36} />
                <span className="text-[11px] font-semibold uppercase tracking-wider text-slate-500">Score</span>
              </div>
              {company && (
                <InfoChip tone="indigo" icon={<Building2 className="w-3 h-3" />} to={`/companies/${company.id}`}>{company.name}</InfoChip>
              )}
              {place && establishmentAddress(lead) && (
                <InfoChip tone="violet" icon={<MapPin className="w-3 h-3" />} href={mapUrl} external>
                  {establishmentAddress(lead)}
                </InfoChip>
              )}
              {place && lead.contactPersonName && (
                <InfoChip tone="purple" icon={<UserRound className="w-3 h-3" />}>
                  {lead.contactPersonName}{lead.contactPersonRole ? ` · ${lead.contactPersonRole}` : ''}
                </InfoChip>
              )}
              {site && (
                <InfoChip tone="teal" icon={<Globe className="w-3 h-3" />} href={site} external>{websiteLabel(lead.website)}</InfoChip>
              )}
              {lead.email && (
                <InfoChip
                  tone="sky"
                  icon={<Mail className="w-3 h-3" />}
                  href={`mailto:${lead.email}`}
                  trailing={<CopyButton label="Copy email" copied={copiedField === 'Email'} onClick={() => copyToClipboard(lead.email!, 'Email')} />}
                >
                  {lead.email}
                </InfoChip>
              )}
              {lead.phone && (
                <InfoChip
                  tone="teal"
                  icon={<Phone className="w-3 h-3" />}
                  href={`tel:${lead.phone}`}
                  trailing={<CopyButton label="Copy phone" copied={copiedField === 'Phone'} onClick={() => copyToClipboard(lead.phone!, 'Phone')} />}
                >
                  {lead.phone}
                </InfoChip>
              )}
              {assignee && (
                <InfoChip tone="purple" icon={<UserIcon className="w-3 h-3" />}>{assignee.name}</InfoChip>
              )}
              {referredByName && (
                <InfoChip
                  tone="violet"
                  icon={<UserPlus className="w-3 h-3" />}
                  to={lead.referredByContactId ? `/contacts/${lead.referredByContactId}` : undefined}
                >
                  Referred by {referredByName}
                </InfoChip>
              )}
            </motion.div>
          </PageHero>

          {/* Body: everything else in two columns, so the page uses its width. */}
          <div className="grid w-full gap-5 lg:grid-cols-[minmax(0,1fr)_340px] xl:grid-cols-[minmax(0,1fr)_380px]">
            {/* Main column */}
            <div className="min-w-0 space-y-4">
              {/* A meeting asked for on the website waits for an answer, so it comes first.
                  Approving it moves the lead's stage and writes to its activity: both are read again. */}
              <MeetingRequestsCard leadId={lead.id} leadName={lead.name} readOnly={isReadOnly} onChanged={refreshLead} />
              <motion.div {...rise(0.14)}>
                <NextActionsSlot className="mb-4" />
                {/* Status ↔ pipeline relationship: how the automation is behaving,
                    or a one-click resolution when the two disagree. */}
                <StatusSyncStrip
                  className="mb-3"
                  drift={statusSyncView.drift}
                  reasons={statusSyncView.reasons}
                  disabled={lead.isConverted || isReadOnly}
                  onApply={(name) => applyDerivedStatus(name)}
                />
                {/* Where a converted lead went, and the way back. Someone who converted too
                    early looked here for the welcome letter (it goes from the deal) and for
                    a way to undo it; neither was anywhere. */}
                {lead.isConverted && (
                  <div className="mb-3 flex flex-col gap-3 rounded-2xl border border-emerald-200 bg-emerald-50/70 p-3.5 sm:flex-row sm:items-center sm:justify-between">
                    <div className="flex min-w-0 items-start gap-2.5 text-sm text-emerald-900">
                      <Info className="mt-0.5 h-4 w-4 shrink-0" aria-hidden />
                      <div className="min-w-0 space-y-1">
                        <p>{t(lead.convertedToDealId ? 'leadConversion.converted.withDeal' : 'leadConversion.converted.noDeal')}</p>
                        {!isReadOnly && <p className="text-xs text-emerald-800">{t('leadConversion.converted.phases')}</p>}
                      </div>
                    </div>
                    <div className="flex shrink-0 flex-wrap items-center gap-2">
                      {lead.convertedToDealId && (
                        <Button asChild size="sm" className="gap-1.5 bg-emerald-600 hover:bg-emerald-700">
                          <Link to={`/deals/${lead.convertedToDealId}`}><Handshake className="h-4 w-4" /> {t('leadConversion.converted.openDeal')}</Link>
                        </Button>
                      )}
                      {!isReadOnly && (
                        <Button type="button" size="sm" variant="outline" onClick={() => setUndoOpen(true)} className="gap-1.5 bg-white">
                          <Undo2 className="h-4 w-4" /> {t('leadConversion.undo.button')}
                        </Button>
                      )}
                    </div>
                  </div>
                )}
                {/* Why Convert is greyed out, where the two missing steps are recorded. */}
                {!lead.isConverted && convertBlocked && !isReadOnly && (
                  <p id="lead-convert-rule" className="mb-3 flex items-start gap-2 rounded-xl border border-amber-200 bg-amber-50 px-3 py-2 text-sm text-amber-900">
                    <Info className="mt-0.5 h-4 w-4 shrink-0" aria-hidden />
                    {t('leadConversion.notReadyHint')}
                  </p>
                )}
                {/* `previewStatus` is withheld from a viewer: the chips are disabled,
                    so a "→ Qualified" hint would advertise something they cannot do.
                    The phases stay open on a converted lead (a signature or a deposit is
                    often recorded afterwards); only its status is left alone, and there
                    is nothing left to convert it to. */}
                <LeadPipelineTracker
                  value={pipeline}
                  disabled={isReadOnly}
                  onChange={savePipeline}
                  previewStatus={isReadOnly || lead.isConverted ? undefined : (patch) => statusSync.preview(lead, pipeline, patch)}
                  onConvert={isReadOnly || lead.isConverted || convertBlocked ? undefined : () => navigate(`/leads?convertLeadId=${lead.id}`)}
                />
              </motion.div>

              {/* Sits directly under the tracker because it drives it: sending
                  satisfies the Contract phase and full execution satisfies the
                  Signature phase, and the server moves the status with them. */}
              <motion.div {...rise(0.2)}>
                <ContractPanel leadId={lead.id} leadName={lead.name} readOnly={isReadOnly} onLeadChanged={refreshLead} />
              </motion.div>

              {/* Tab bar: a pill that slides to the tab you pick. */}
              <div className="sticky top-[52px] z-20 flex items-center gap-1 rounded-2xl border border-slate-200/80 bg-white/85 p-1 shadow-sm backdrop-blur-md">
                <TabButton active={tab === 'activity'} tone="indigo" onClick={() => setTab('activity')} icon={<MessageSquarePlus className="w-4 h-4" />} count={activities.length}>
                  Activity
                </TabButton>
                <TabButton active={tab === 'tasks'} tone="orange" onClick={() => setTab('tasks')} icon={<CheckCircle2 className="w-4 h-4" />} count={openTaskCount}>
                  Tasks
                </TabButton>
                <TabButton active={tab === 'notes'} tone="emerald" onClick={() => setTab('notes')} icon={<FileText className="w-4 h-4" />} count={noteActivities.length}>
                  Notes
                </TabButton>
              </div>

              <AnimatePresence mode="wait" initial={false}>
              <motion.div
                key={tab}
                initial={reduce ? false : { opacity: 0, y: 10 }}
                animate={{ opacity: 1, y: 0 }}
                exit={reduce ? { opacity: 0, transition: { duration: 0 } } : { opacity: 0, y: -6, transition: { duration: 0.14 } }}
                transition={{ duration: 0.24, ease: EASE }}
              >
              {tab === 'activity' && (
                <div className="space-y-5">
                  {/* Quick note composer — writers only */}
                  {!isReadOnly && (
                  <div className="rounded-2xl border border-slate-200 bg-white p-4 shadow-sm transition-[border-color,box-shadow] duration-300 focus-within:border-amber-300 focus-within:shadow-lg focus-within:shadow-amber-500/15 focus-within:ring-4 focus-within:ring-amber-200/40">
                    {/* Warms up while writing: an amber border and a soft glow. */}
                    <label htmlFor="lead-note-draft" className="flex items-center gap-2 text-[11px] font-semibold uppercase tracking-wider text-slate-500">
                      <span className="flex h-6 w-6 items-center justify-center rounded-lg bg-gradient-to-br from-amber-400 to-orange-500 text-white shadow-sm" aria-hidden>
                        <FileText className="h-3.5 w-3.5" />
                      </span>
                      Add a note
                    </label>
                    <MentionTextarea
                      id="lead-note-draft"
                      value={noteDraft}
                      onChange={setNoteDraft}
                      people={people}
                      onKeyDown={(e) => {
                        if ((e.metaKey || e.ctrlKey) && e.key === 'Enter') { e.preventDefault(); handleAddNote(); }
                      }}
                      rows={2}
                      placeholder="Capture a quick thought — @mention a teammate to tell them. Cmd/Ctrl+Enter to save."
                      className="mt-2 w-full resize-none rounded-lg border border-slate-200 bg-amber-50/30 px-3 py-2 text-sm placeholder:text-slate-400 focus:border-amber-300 focus:bg-white focus:outline-none focus:ring-2 focus:ring-amber-300/40"
                    />
                    <div className="mt-2 flex items-center justify-end">
                      <Button size="sm" onClick={handleAddNote} disabled={!noteDraft.trim() || savingNote} className="gap-1.5 rounded-xl bg-gradient-to-r from-amber-500 to-orange-500 text-white shadow shadow-orange-500/25 hover:opacity-95">
                        {savingNote ? <Loader2 className="w-3.5 h-3.5 animate-spin" /> : <Plus className="w-3.5 h-3.5" />}
                        Save note
                      </Button>
                    </div>
                  </div>
                  )}

                  {/* Email composer — sending also logs an activity, so writers only */}
                  {lead.email && !isReadOnly && (
                    <details className="rounded-2xl border border-slate-200 bg-white shadow-sm group">
                      <summary className="flex cursor-pointer list-none items-center justify-between gap-3 px-4 py-3 text-sm font-semibold text-slate-700 hover:bg-slate-50">
                        <span className="inline-flex items-center gap-2">
                          <span className="flex h-6 w-6 items-center justify-center rounded-lg bg-gradient-to-br from-purple-500 to-fuchsia-600 text-white shadow-sm" aria-hidden>
                            <Mail className="h-3.5 w-3.5" />
                          </span>
                          Compose email to {lead.name}
                        </span>
                        <Pencil className="w-3.5 h-3.5 text-slate-300 group-open:rotate-90 transition-transform" />
                      </summary>
                      <div className="space-y-2 border-t border-slate-100 p-4">
                        <input
                          value={emailSubject}
                          onChange={(e) => setEmailSubject(e.target.value)}
                          aria-label={`Subject of the email to ${lead.name}`}
                          placeholder="Subject"
                          className="w-full rounded-lg border border-slate-200 px-3 py-2 text-sm focus:border-indigo-400 focus:outline-none focus:ring-2 focus:ring-indigo-400/30"
                        />
                        <textarea
                          value={emailBody}
                          onChange={(e) => setEmailBody(e.target.value)}
                          rows={4}
                          aria-label={`Message to ${lead.name}`}
                          placeholder="Write your message…"
                          className="w-full resize-none rounded-lg border border-slate-200 px-3 py-2 text-sm focus:border-indigo-400 focus:outline-none focus:ring-2 focus:ring-indigo-400/30"
                        />
                        <div className="flex items-center justify-end">
                          <Button size="sm" onClick={handleSendEmail} disabled={!emailBody.trim() || sendingEmail} className="gap-1.5 rounded-xl bg-gradient-to-r from-purple-600 to-fuchsia-600 text-white shadow shadow-fuchsia-500/25 hover:opacity-95">
                            {sendingEmail ? <Loader2 className="w-3.5 h-3.5 animate-spin" /> : <Mail className="w-3.5 h-3.5" />}
                            Log & open in mail client
                          </Button>
                        </div>
                      </div>
                    </details>
                  )}

                  <ActivityTimeline activities={activities} />
                </div>
              )}

              {tab === 'tasks' && (
                <div className="space-y-4">
                  {!isReadOnly && (
                  <div className="rounded-2xl border border-slate-200 bg-gradient-to-br from-white to-orange-50/40 p-4 shadow-sm transition-shadow focus-within:shadow-md focus-within:shadow-orange-500/10">
                    <label className="flex items-center gap-2 text-[11px] font-semibold uppercase tracking-wider text-slate-500">
                      <span className="flex h-6 w-6 items-center justify-center rounded-lg bg-gradient-to-br from-orange-500 to-pink-500 text-white shadow-sm" aria-hidden>
                        <Plus className="h-3.5 w-3.5" />
                      </span>
                      New task
                    </label>
                    <div className="mt-1.5 flex flex-col gap-2 sm:flex-row">
                      <input
                        value={newTaskTitle}
                        onChange={(e) => setNewTaskTitle(e.target.value)}
                        onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); handleAddTask(); } }}
                        placeholder="What needs doing?"
                        className="flex-1 rounded-lg border border-slate-200 px-3 py-2 text-sm focus:border-indigo-400 focus:outline-none focus:ring-2 focus:ring-indigo-400/30"
                      />
                      <input
                        type="datetime-local"
                        value={newTaskDue}
                        onChange={(e) => setNewTaskDue(e.target.value)}
                        className="rounded-lg border border-slate-200 px-3 py-2 text-sm focus:border-indigo-400 focus:outline-none focus:ring-2 focus:ring-indigo-400/30"
                      />
                      <Button size="sm" onClick={handleAddTask} disabled={!newTaskTitle.trim() || creatingTask} className="gap-1.5 rounded-xl bg-gradient-to-r from-orange-500 to-pink-500 text-white shadow shadow-pink-500/25 hover:opacity-95">
                        {creatingTask ? <Loader2 className="w-3.5 h-3.5 animate-spin" /> : <Plus className="w-3.5 h-3.5" />}
                        Add
                      </Button>
                    </div>
                  </div>
                  )}

                  {tasks.length === 0 ? (
                    <div className="rounded-2xl border border-dashed border-orange-200 bg-gradient-to-br from-white via-orange-50/40 to-pink-50/40 px-6 py-10 text-center">
                      <motion.span
                        aria-hidden
                        className="mx-auto flex h-12 w-12 items-center justify-center rounded-2xl bg-gradient-to-br from-orange-500 to-pink-500 text-white shadow-lg shadow-pink-500/25"
                        animate={reduce ? undefined : { y: [0, -6, 0], rotate: [0, -6, 6, 0] }}
                        transition={{ duration: 2.8, repeat: Infinity, ease: 'easeInOut' }}
                      >
                        <CheckCircle2 className="h-6 w-6" />
                      </motion.span>
                      <p className="mt-3 text-sm font-medium text-slate-600">No tasks yet.</p>
                      <p className="mt-0.5 text-xs text-slate-500">Add one above, and tick it off here when it is done.</p>
                    </div>
                  ) : (
                    <ul className="space-y-2">
                      <AnimatePresence mode="popLayout" initial={false}>
                      {sortedTasks.map((t) => {
                        const overdue = t.status !== 'completed' && isOverdue(t.dueDateUtc);
                        return (
                          <motion.li
                            key={t.id}
                            layout={reduce ? false : 'position'}
                            initial={reduce ? false : { opacity: 0, y: -8, scale: 0.98 }}
                            animate={{ opacity: t.status === 'completed' ? 0.6 : 1, y: 0, scale: 1 }}
                            exit={reduce ? { opacity: 0, transition: { duration: 0 } } : { opacity: 0, x: 32, transition: { duration: 0.2 } }}
                            transition={{ duration: 0.3, ease: EASE }}
                            className={cn(
                            'group flex items-start gap-3 rounded-2xl border border-l-4 px-4 py-3 transition-[border-color,box-shadow,background-color] hover:shadow-md',
                            t.status === 'completed'
                              ? 'border-emerald-200 border-l-emerald-400 bg-emerald-50/40'
                              : overdue
                                ? 'border-red-200 border-l-red-500 bg-gradient-to-r from-red-50/60 to-white'
                                : t.priority === 'high'
                                  ? 'border-slate-200 border-l-pink-500 bg-white'
                                  : t.priority === 'medium'
                                    ? 'border-slate-200 border-l-amber-400 bg-white'
                                    : 'border-slate-200 border-l-sky-300 bg-white',
                          )}>
                            <span className="relative mt-0.5 flex shrink-0">
                            <Confetti fire={taskBurst?.id === t.id ? taskBurst.at : 0} count={14} spread={42} />
                            <motion.button
                              type="button"
                              whileTap={reduce ? undefined : { scale: 0.85 }}
                              onClick={() => toggleTask(t)}
                              aria-label={t.status === 'completed' ? 'Mark task as not done' : 'Mark task as done'}
                              className={cn(
                                'flex h-5 w-5 shrink-0 items-center justify-center rounded-md border-2 transition-colors',
                                t.status === 'completed'
                                  ? 'border-emerald-500 bg-gradient-to-br from-emerald-400 to-teal-500 text-white'
                                  : 'border-slate-300 bg-white hover:border-emerald-400 hover:bg-emerald-50',
                              )}
                            >
                              <AnimatePresence initial={false}>
                                {t.status === 'completed' && (
                                  <motion.span
                                    initial={reduce ? false : { scale: 0, rotate: -45 }}
                                    animate={{ scale: 1, rotate: 0 }}
                                    exit={reduce ? { opacity: 0 } : { scale: 0 }}
                                    transition={{ type: 'spring', stiffness: 500, damping: 22 }}
                                    className="inline-flex"
                                  >
                                    <CheckCircle2 className="w-3 h-3" />
                                  </motion.span>
                                )}
                              </AnimatePresence>
                            </motion.button>
                            </span>
                            <div className="min-w-0 flex-1">
                              <p className={cn('text-sm font-medium text-slate-800', t.status === 'completed' && 'line-through text-slate-500')}>
                                {t.title}
                              </p>
                              {t.dueDateUtc && (
                                <p className={cn(
                                  'mt-0.5 inline-flex items-center gap-1 text-xs',
                                  overdue ? 'font-semibold text-red-600' : 'text-slate-500',
                                )}>
                                  {overdue && <AlertCircle className="w-3 h-3" />}
                                  {overdue ? 'Overdue · ' : 'Due '}{formatFull(t.dueDateUtc)}
                                </p>
                              )}
                            </div>
                            <div className="flex shrink-0 items-center gap-1">
                              <span className={cn(
                                'text-[10px] font-bold uppercase tracking-wider rounded-full px-2 py-0.5',
                                t.priority === 'high'
                                  ? 'bg-gradient-to-r from-pink-500 to-rose-500 text-white shadow-sm shadow-pink-500/30'
                                  : t.priority === 'medium'
                                    ? 'bg-amber-100 text-amber-700'
                                    : 'bg-sky-50 text-sky-600',
                              )}>{t.priority}</span>
                              <WriteOnly permission={[PERMISSION.EditRecords, PERMISSION.DeleteRecords]} all>
                                <button
                                  type="button"
                                  onClick={() => handleDeleteTask(t)}
                                  aria-label="Delete task"
                                  className="flex h-7 w-7 items-center justify-center rounded-md text-slate-300 opacity-0 transition-all hover:bg-red-50 hover:text-red-600 focus-visible:opacity-100 group-hover:opacity-100"
                                >
                                  <Trash2 className="w-3.5 h-3.5" />
                                </button>
                              </WriteOnly>
                            </div>
                          </motion.li>
                        );
                      })}
                      </AnimatePresence>
                    </ul>
                  )}
                </div>
              )}

              {tab === 'notes' && (
                <div className="space-y-4">
                  <InlineField
                    label="Description"
                    value={lead.description ?? ''}
                    onSave={saveDescription}
                    variant="textarea"
                    readOnly={isReadOnly}
                    placeholder="Add a longer description, context, or qualification notes…"
                    emptyHint="Click to add a description"
                  />
                  <ActivityTimeline
                    activities={noteActivities}
                    emptyHint="No notes yet. Click ‘Add a note’ on the Activity tab."
                    emptyDetail="Notes you save show up here, newest first."
                  />
                </div>
              )}
              </motion.div>
              </AnimatePresence>
            </div>

            {/* Sidebar: compact, colour-coded cards beside the pipeline from the top, so the
                whole page scrolls as one. They arrive one after another. */}
            <aside className="min-w-0 space-y-3">
              {/* AI assist — derived engagement score + recommended next action. */}
              <motion.div {...card(0)}>
                <AiNextActionCard
                  lead={lead}
                  activities={activities}
                  tasks={tasks}
                  className="overflow-hidden rounded-2xl border border-indigo-200/70 bg-gradient-to-br from-indigo-50/80 via-white to-fuchsia-50/40 shadow-sm"
                  onAct={(kind) => {
                    if (kind === 'convert') navigate(`/leads?convertLeadId=${lead.id}`);
                    else if (kind === 'task') setTab('tasks');
                    else setTab('activity');
                  }}
                />
              </motion.div>

              {/* Next step — the most urgent open task, one glance and one click away. */}
              <motion.div {...card(1)}>
                <SideCard
                  title="Next step"
                  tone={nextTask && isOverdue(nextTask.dueDateUtc) ? 'rose' : 'orange'}
                  icon={nextTask && isOverdue(nextTask.dueDateUtc) ? <AlertCircle className="w-3.5 h-3.5" /> : <Clock className="w-3.5 h-3.5" />}
                  action={(
                    <button
                      type="button"
                      onClick={() => setTab('tasks')}
                      className="-my-1 inline-flex min-h-6 items-center rounded px-1 text-[11px] font-semibold text-indigo-600 hover:text-indigo-800 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-indigo-400"
                    >
                      {nextTask ? 'All tasks' : 'Add task'}
                    </button>
                  )}
                >
                  {nextTask ? (
                    <div className="flex items-start gap-3">
                      <button
                        type="button"
                        onClick={() => toggleTask(nextTask)}
                        aria-label="Mark next step done"
                        className="flex h-6 w-6 shrink-0 items-center justify-center rounded-md border-2 border-slate-300 bg-white transition-colors hover:border-emerald-400 hover:bg-emerald-50"
                      />
                      <div className="min-w-0 flex-1">
                        <p className="text-sm font-medium text-slate-800">{nextTask.title}</p>
                        {nextTask.dueDateUtc ? (
                          <p className={cn(
                            'mt-0.5 inline-flex items-center gap-1 text-xs',
                            isOverdue(nextTask.dueDateUtc) ? 'font-semibold text-red-600' : 'text-slate-500',
                          )}>
                            {isOverdue(nextTask.dueDateUtc) ? 'Overdue · ' : 'Due '}{formatFull(nextTask.dueDateUtc)}
                          </p>
                        ) : (
                          <p className="mt-0.5 text-xs text-slate-500">No due date</p>
                        )}
                      </div>
                    </div>
                  ) : (
                    <button
                      type="button"
                      onClick={() => setTab('tasks')}
                      className="flex w-full items-center gap-2 rounded-lg border border-dashed border-orange-200 px-3 py-2 text-left text-sm text-slate-500 transition-colors hover:border-orange-300 hover:bg-orange-50/50 hover:text-orange-700"
                    >
                      <Plus className="w-4 h-4" />
                      Add a follow-up task
                    </button>
                  )}
                </SideCard>
              </motion.div>

              {/* Who referred this lead: visible to the whole team, and editable here. */}
              <motion.div {...card(2)}>
                <ReferralCard lead={lead} contacts={contacts} readOnly={isReadOnly} onChange={saveReferral} />
              </motion.div>

              {/* Spouse or partner (the couples package) and family, from either side: a person's. */}
              {!place && (
                <motion.div {...card(2)}>
                  <RelationshipsCard
                    owner={{ leadId: lead.id }}
                    personName={lead.name}
                    contacts={contacts}
                    readOnly={isReadOnly}
                    onChanged={noteRelationship}
                  />
                </motion.div>
              )}

              {/* An establishment: where and what it is, then the person to speak to there. */}
              {place && (
                <>
                  <motion.div {...card(3)}>
                    <SideCard title="Establishment" tone="violet" icon={<Store className="w-3.5 h-3.5" />}>
                      <EstablishmentDetails lead={lead} readOnly={isReadOnly} patch={patchLead} />
                    </SideCard>
                  </motion.div>
                  <motion.div {...card(3)}>
                    <SideCard title="Contact person" tone="sky" icon={<UserRound className="w-3.5 h-3.5" />}>
                      <ContactPersonDetails lead={lead} readOnly={isReadOnly} patch={patchLead} />
                      {/* The language the person spoken to there is written to in. */}
                      <div className="mt-2.5"><LeadLanguageField lead={lead} readOnly={isReadOnly} save={saveLanguage} /></div>
                    </SideCard>
                  </motion.div>
                </>
              )}

              {/* The club: the member this lead became, their applications and household. */}
              <motion.div {...card(2)}>
                <PersonMembershipCard kind="lead" id={lead.id} personName={lead.name} readOnly={isReadOnly} />
              </motion.div>

              {/* Contact: the fields edit in place. */}
              {!place && (
              <motion.div {...card(3)}>
                <SideCard title="Contact" tone="sky" icon={<UserIcon className="w-3.5 h-3.5" />}>
                  <div className="space-y-2.5">
                    <InlineField label="Name" value={lead.name} onSave={saveName} readOnly={isReadOnly} icon={<UserIcon className="w-3.5 h-3.5" />} />
                    <InlineField label="Email" type="email" value={lead.email ?? ''} onSave={saveEmail} readOnly={isReadOnly} icon={<Mail className="w-3.5 h-3.5" />} />
                    <InlineField label="Phone" type="tel" value={lead.phone ?? ''} onSave={savePhone} readOnly={isReadOnly} icon={<Phone className="w-3.5 h-3.5" />} />
                    <LeadLanguageField lead={lead} readOnly={isReadOnly} save={saveLanguage} />
                    {lead.firstResponseDueAtUtc && (
                      <p className="text-xs text-slate-500">
                        First response due {new Date(lead.firstResponseDueAtUtc).toLocaleString(currentDateLocale())}
                        {lead.slaBreached ? ' · late' : lead.firstResponseAtUtc ? ' · answered' : ' · waiting'}
                        {lead.enrichedDomain ? ` · company from ${lead.enrichedDomain}` : ''}
                      </p>
                    )}
                  </div>
                </SideCard>
              </motion.div>
              )}

              {/* Details: company, source, stage and owner side by side, two to a row. */}
              <motion.div {...card(4)}>
                <SideCard title="Details" tone="violet" icon={<Sparkles className="w-3.5 h-3.5" />}>
                  <div className="grid grid-cols-2 gap-x-3 gap-y-2.5">
                    <SidebarSelectField label="Company" htmlFor="lead-company" icon={<Building2 className="w-3 h-3 text-indigo-400" />}>
                      <Select value={lead.companyId ?? ''} disabled={isReadOnly} onValueChange={whenChosen((v) => setCompanyId(v === '__none__' ? '' : v))}>
                        <SelectTrigger id="lead-company" className="h-9 text-sm">
                          <SelectValue placeholder="No company" />
                        </SelectTrigger>
                        <SelectContent>
                          <SelectItem value="__none__">No company</SelectItem>
                          {companies.map((c) => (
                            <SelectItem key={c.id} value={c.id}>{c.name}</SelectItem>
                          ))}
                        </SelectContent>
                      </Select>
                    </SidebarSelectField>
                    <SidebarSelectField label="Owner" htmlFor="lead-owner" icon={<UserIcon className="w-3 h-3 text-purple-400" />}>
                      <Select value={lead.assignedToId ?? '__none__'} disabled={isReadOnly} onValueChange={(v) => setAssignment(v === '__none__' ? '' : v)}>
                        <SelectTrigger id="lead-owner" className="h-9 text-sm">
                          <SelectValue placeholder="Unassigned" />
                        </SelectTrigger>
                        <SelectContent>
                          <SelectItem value="__none__">Unassigned</SelectItem>
                          {orgMembers.map((m) => (
                            <SelectItem key={m.userId} value={m.userId}>{m.name}</SelectItem>
                          ))}
                        </SelectContent>
                      </Select>
                    </SidebarSelectField>
                    <SidebarSelectField label="Source" htmlFor="lead-source" icon={<Sparkles className="w-3 h-3 text-orange-400" />}>
                      <Select value={lead.source ?? ''} disabled={isReadOnly} onValueChange={setSource}>
                        <SelectTrigger id="lead-source" className="h-9 text-sm">
                          <SelectValue placeholder="Not set" />
                        </SelectTrigger>
                        <SelectContent>
                          {sourceOptions.map((s) => (
                            <SelectItem key={s.id} value={s.name}>{s.name}</SelectItem>
                          ))}
                        </SelectContent>
                      </Select>
                    </SidebarSelectField>
                    <SidebarSelectField label="Stage" htmlFor="lead-stage" icon={<CheckCircle2 className="w-3 h-3 text-emerald-400" />}>
                      <Select value={lead.lifecycleStage ?? ''} disabled={isReadOnly} onValueChange={setLifecycle}>
                        <SelectTrigger id="lead-stage" className="h-9 text-sm">
                          <SelectValue placeholder="Not set" />
                        </SelectTrigger>
                        <SelectContent>
                          {LIFECYCLE_STAGES.map((s) => (
                            <SelectItem key={s} value={s}>{s}</SelectItem>
                          ))}
                        </SelectContent>
                      </Select>
                    </SidebarSelectField>
                  </div>
                </SideCard>
              </motion.div>

              {/* History: who changed what, from what to what, and when; read-only roles see it
                  too. It replaced the status timeline that sat in the Contact card: status
                  moves are in it, with every other change. Read again whenever the lead moves. */}
              <motion.div {...card(4)}>
                <SideCard title={t('leadHistory.title')} tone="slate" icon={<History className="w-3.5 h-3.5" />}>
                  <LeadHistory
                    key={lead.id}
                    leadId={lead.id}
                    refreshKey={[lead.status, lead.version, lead.referredByContactId, historyTick].join('|')}
                  />
                </SideCard>
              </motion.div>

              {/* Tags intentionally not surfaced here yet: the backend's
                  UpdateLeadRequest has no Tags field, so any add/remove would
                  silently fail to persist. Re-enable once the backend gains
                  Lead.Tags support. */}

              {/* Sales Tracker (Excel-parity fields for pre-sales pipeline) */}
              <motion.div {...card(5)}>
                <SalesTrackerCard
                  lead={lead}
                  statusSync={statusSync}
                  readOnly={isReadOnly}
                  onSaved={(updated) => {
                    setLead((prev) => (prev ? { ...prev, ...updated } : prev));
                    askToConvertIfReady(lead.pipelineState, updated);
                  }}
                />
              </motion.div>

              {/* Tags on the lead */}
              <motion.div {...card(6)} className="rounded-2xl border border-slate-200 bg-white p-4 shadow-sm">
                <RecordTagsEditor entityType="lead" recordId={lead.id} />
              </motion.div>

              {/* Custom fields (renders only when defined for leads) */}
              <motion.div {...card(6)}>
                <CustomFieldsCard entityType="lead" recordId={lead.id} className="rounded-2xl border border-slate-200 bg-white p-4 shadow-sm" />
              </motion.div>

              {/* Attachments */}
              <motion.div {...card(7)}>
                <AttachmentsCard entityType="lead" recordId={lead.id} className="rounded-2xl border border-slate-200 bg-white p-4 shadow-sm" />
              </motion.div>
            </aside>
          </div>
        </main>
      </PageTransition>

      {/* Delete confirm */}
      <AlertDialog open={deleteOpen} onOpenChange={setDeleteOpen}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Delete this lead?</AlertDialogTitle>
            <AlertDialogDescription>
              {lead.name} will be permanently removed along with all related activities. This cannot be undone.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel disabled={deleting}>Cancel</AlertDialogCancel>
            <AlertDialogAction onClick={handleDelete} disabled={deleting} className="bg-red-600 hover:bg-red-700">
              {deleting ? <Loader2 className="w-4 h-4 animate-spin" /> : 'Delete'}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>

      {/* The signature and the deposit are recorded: convert now? */}
      <AlertDialog open={convertAskOpen} onOpenChange={setConvertAskOpen}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{t('leadConversion.ready.title')}</AlertDialogTitle>
            <AlertDialogDescription>{t('leadConversion.ready.body', { name: lead.name })}</AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>{t('leadConversion.ready.later')}</AlertDialogCancel>
            <AlertDialogAction onClick={() => navigate(`/leads?convertLeadId=${lead.id}`)}>
              {t('leadConversion.ready.convert')}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>

      {/* Undo a conversion. Opens on the safe button: nothing is deleted, but it is not a click to make by accident. */}
      <AlertDialog open={undoOpen} onOpenChange={(open) => { if (!undoing) setUndoOpen(open); }}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{t('leadConversion.undo.title')}</AlertDialogTitle>
            <AlertDialogDescription>
              {t('leadConversion.undo.body', { name: lead.name })}{' '}
              {t(lead.convertedToDealId ? 'leadConversion.undo.keepsDeal' : 'leadConversion.undo.keepsContact')}
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel disabled={undoing}>{t('leadConversion.undo.back')}</AlertDialogCancel>
            <AlertDialogAction
              onClick={(e) => { e.preventDefault(); void handleUndoConversion(); }}
              disabled={undoing}
            >
              {undoing ? <><Loader2 className="h-4 w-4 animate-spin" /> {t('leadConversion.undo.working')}</> : t('leadConversion.undo.confirm')}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>

      {/* Full lead editor — same multi-step dialog used on the leads list, so
          every field (incl. Referred by) is editable from the detail page. */}
      <AddLeadDialog
        open={editOpen}
        onOpenChange={setEditOpen}
        editingLead={lead}
        form={editForm}
        setForm={setEditForm}
        companies={companies}
        contacts={contacts}
        sourceOptions={sourceOptions}
        statusOptions={statusOptions}
        onSubmit={handleEditSubmit}
        saving={savingEdit}
      />

      {reachEmail && (
        <EmailComposerDialog
          open={emailOpen}
          onOpenChange={setEmailOpen}
          to={reachEmail}
          recipientName={(place ? lead.contactPersonName : lead.name) || undefined}
          company={(place ? lead.name : lead.companyName) || undefined}
          context={{ leadId: lead.id }}
          language={leadLanguage(lead, workspaceLanguage)}
          aiContext={`${lead.name}${lead.companyName ? ` at ${lead.companyName}` : ''} · ${lead.status} lead`}
          onSent={() => {
            getActivitiesByLead(lead.id).then(setActivities).catch(() => {});
            void bumpLastContacted();
          }}
        />
      )}

      <SaveLeadAsContactDialog
        open={saveContactOpen}
        onOpenChange={setSaveContactOpen}
        lead={lead}
        companyName={company?.name ?? lead.companyName}
        existingContacts={contacts}
        onCreated={() => { getActivitiesByLead(lead.id).then(setActivities).catch(() => {}); }}
      />
    </div>
  );
}

// ---- Small inline components ----

type Tone = 'indigo' | 'orange' | 'emerald' | 'sky' | 'teal' | 'purple' | 'violet' | 'amber' | 'rose' | 'slate';

const TAB_PILL: Partial<Record<Tone, string>> = {
  indigo: 'from-indigo-500 to-violet-500 shadow-indigo-500/25',
  orange: 'from-orange-500 to-pink-500 shadow-orange-500/25',
  emerald: 'from-emerald-500 to-teal-500 shadow-emerald-500/25',
};

/** One tab of the segmented bar. A coloured pill slides to the tab picked. */
function TabButton({
  active, onClick, icon, children, tone, count,
}: { active: boolean; onClick: () => void; icon: React.ReactNode; children: React.ReactNode; tone: Tone; count: number }) {
  const reduce = useMotionPreference();
  return (
    <button
      type="button"
      onClick={onClick}
      className={cn(
        'relative flex min-w-0 flex-1 items-center justify-center gap-1.5 rounded-xl px-2 py-2 text-sm sm:px-3 font-semibold transition-colors sm:flex-none',
        active ? 'text-white' : 'text-slate-500 hover:bg-slate-100/70 hover:text-slate-800',
      )}
      aria-current={active ? 'page' : undefined}
    >
      {active && (
        <motion.span
          aria-hidden
          layoutId="lead-detail-tab-pill"
          transition={reduce ? { duration: 0 } : { type: 'spring', stiffness: 480, damping: 36 }}
          className={cn('absolute inset-0 rounded-xl bg-gradient-to-r shadow-md', TAB_PILL[tone])}
        />
      )}
      <span className="relative z-10 inline-flex items-center gap-1.5">
        {icon}
        {children}
        <span
          className={cn(
            'inline-flex min-w-5 items-center justify-center rounded-full px-1.5 text-[10px] font-bold tabular-nums',
            active ? 'bg-white/25 text-white' : 'bg-slate-100 text-slate-500',
          )}
        >
          {count}
        </span>
      </span>
    </button>
  );
}

const CHIP_TONE: Record<Tone, string> = {
  indigo: 'bg-indigo-50 text-indigo-700 ring-indigo-100 hover:bg-indigo-100',
  sky: 'bg-sky-50 text-sky-700 ring-sky-100 hover:bg-sky-100',
  teal: 'bg-teal-50 text-teal-700 ring-teal-100 hover:bg-teal-100',
  purple: 'bg-purple-50 text-purple-700 ring-purple-100 hover:bg-purple-100',
  violet: 'bg-violet-50 text-violet-700 ring-violet-100 hover:bg-violet-100',
  orange: 'bg-orange-50 text-orange-700 ring-orange-100 hover:bg-orange-100',
  emerald: 'bg-emerald-50 text-emerald-700 ring-emerald-100 hover:bg-emerald-100',
  amber: 'bg-amber-50 text-amber-700 ring-amber-100 hover:bg-amber-100',
  rose: 'bg-rose-50 text-rose-700 ring-rose-100 hover:bg-rose-100',
  slate: 'bg-slate-50 text-slate-600 ring-slate-200 hover:bg-slate-100',
};

/** A coloured chip in the header: a way to reach the person, or something about them. */
function InfoChip({ tone, icon, to, href, external, trailing, children }: {
  tone: Tone;
  icon: React.ReactNode;
  to?: string;
  href?: string;
  /** Opens in a new tab: a map or a website. */
  external?: boolean;
  trailing?: React.ReactNode;
  children: React.ReactNode;
}) {
  const className = cn(
    'inline-flex max-w-[16rem] items-center gap-1.5 rounded-full py-1 pl-1 pr-2.5 text-xs font-medium ring-1 transition-all hover:-translate-y-px hover:shadow-sm',
    CHIP_TONE[tone],
  );
  const inner = (
    <>
      <span className="flex h-5 w-5 shrink-0 items-center justify-center rounded-full bg-white/90 shadow-sm">{icon}</span>
      <span className="truncate">{children}</span>
    </>
  );
  const chip = to
    ? <Link to={to} className={className}>{inner}</Link>
    : href
      ? <a href={href} className={className} {...(external ? { target: '_blank', rel: 'noopener noreferrer' } : {})}>{inner}</a>
      : <span className={className}>{inner}</span>;
  return (
    <motion.span
      className="group/copy inline-flex items-center gap-0.5"
      variants={{ hidden: { opacity: 0, y: 6, scale: 0.95 }, shown: { opacity: 1, y: 0, scale: 1 } }}
      transition={{ type: 'spring', stiffness: 420, damping: 26 }}
    >
      {chip}
      {trailing}
    </motion.span>
  );
}

const CARD_ICON: Partial<Record<Tone, string>> = {
  orange: 'from-orange-500 to-amber-500',
  rose: 'from-rose-500 to-red-500',
  sky: 'from-sky-500 to-blue-500',
  violet: 'from-violet-500 to-fuchsia-500',
  slate: 'from-slate-500 to-slate-700',
};

/** A sidebar card: a coloured icon and a small caps title, then its content. */
function SideCard({ title, tone, icon, action, children }: {
  title: string;
  tone: Tone;
  icon: React.ReactNode;
  action?: React.ReactNode;
  children: React.ReactNode;
}) {
  return (
    <section className={cn(
      'overflow-hidden rounded-2xl border bg-white shadow-sm transition-shadow hover:shadow-md',
      tone === 'rose' ? 'border-rose-200' : 'border-slate-200/80',
    )}>
      <div className="flex items-center justify-between gap-2 px-4 pb-1 pt-3">
        <h3 className="flex items-center gap-2 text-[11px] font-semibold uppercase tracking-wider text-slate-500">
          <span className={cn('flex h-6 w-6 items-center justify-center rounded-lg bg-gradient-to-br text-white shadow-sm', CARD_ICON[tone])}>{icon}</span>
          {title}
        </h3>
        {action}
      </div>
      <div className="px-4 pb-4 pt-2">{children}</div>
    </section>
  );
}

/** Labelled wrapper for sidebar <Select> rows so the label has the same
 *  weight & icon style as the click-to-edit InlineField rows above it. */
function SidebarSelectField({
  label, htmlFor, icon, children,
}: { label: string; htmlFor: string; icon?: React.ReactNode; children: React.ReactNode }) {
  return (
    <div>
      <label htmlFor={htmlFor} className="mb-1 flex items-center gap-1 text-[10px] font-semibold uppercase tracking-wider text-slate-500">
        {icon}
        {label}
      </label>
      {children}
    </div>
  );
}

/** Subtle copy-to-clipboard affordance shown beside email/phone in the hero.
 *  Reveals on hover of its `group/copy` parent; flips to a check on success. */
function CopyButton({ onClick, copied, label }: { onClick: () => void; copied: boolean; label: string }) {
  return (
    <button
      type="button"
      onClick={onClick}
      aria-label={label}
      title={label}
      className="inline-flex h-6 w-6 items-center justify-center rounded text-slate-500 opacity-0 transition-all hover:bg-slate-100 hover:text-slate-600 focus-visible:opacity-100 group-hover/copy:opacity-100"
    >
      {copied ? <Check className="w-3 h-3 text-emerald-600" /> : <Copy className="w-3 h-3" />}
    </button>
  );
}

/**
 * Lead score editor — a circular gauge that flips into an inline number input
 * when clicked. The gauge IS the affordance; no separate "Edit" link.
 */
function ScoreEditor({ score, onSave, readOnly = false, size }: { score: number; onSave: (v: string) => Promise<boolean>; readOnly?: boolean; size?: number }) {
  const [editing, setEditing] = useState(false);
  const [draft, setDraft] = useState(String(score));
  const [saving, setSaving] = useState(false);
  const inputRef = useRef<HTMLInputElement | null>(null);

  useEffect(() => {
    if (!editing) setDraft(String(score));
  }, [score, editing]);
  useEffect(() => {
    if (editing) inputRef.current?.focus();
  }, [editing]);

  const commit = async () => {
    if (saving) return;
    if (draft.trim() === String(score)) { setEditing(false); return; }
    setSaving(true);
    const ok = await onSave(draft.trim());
    setSaving(false);
    if (ok) setEditing(false);
  };

  if (editing) {
    return (
      <div className="flex items-center gap-2 rounded-xl border border-indigo-300 bg-white px-2 py-1.5 shadow-sm">
        <span className="text-[11px] font-semibold uppercase tracking-wider text-slate-500">Score</span>
        <input
          ref={inputRef}
          type="number"
          min={0}
          max={100}
          value={draft}
          onChange={(e) => setDraft(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === 'Escape') { e.preventDefault(); setDraft(String(score)); setEditing(false); }
            if (e.key === 'Enter') { e.preventDefault(); commit(); }
          }}
          onBlur={commit}
          className="w-14 rounded-md border border-slate-200 px-1.5 py-1 text-center text-sm font-semibold tabular-nums focus:outline-none focus:ring-2 focus:ring-indigo-400/40"
        />
        {saving && <Loader2 className="w-3.5 h-3.5 animate-spin text-slate-500" />}
      </div>
    );
  }

  return (
    <button
      type="button"
      onClick={() => { if (!readOnly) setEditing(true); }}
      aria-label="Edit lead score"
      className="group relative transition-transform hover:scale-[1.03] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-indigo-400/40 rounded-full"
    >
      <ScoreGauge score={score} size={size} strokeWidth={size && size < 72 ? 5 : undefined} hideCaption={!!size && size < 72} />
      <span className="absolute -bottom-1 -right-1 flex h-6 w-6 items-center justify-center rounded-full bg-white text-slate-500 opacity-0 shadow ring-1 ring-slate-200 transition-opacity group-hover:opacity-100">
        <Pencil className="w-3 h-3" />
      </span>
    </button>
  );
}
