import { useState, useEffect, useMemo, useCallback, useRef } from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import {
  Search, Plus, Building2, User, ArrowRightCircle, Sparkles, Link2, Download, Check,
  Tag, UserPlus, Info, CircleDot, Upload, RefreshCw, Users, Handshake,
  ArrowRight, CheckCircle2, SlidersHorizontal, ArrowUpDown, ArrowUp,
  ArrowDown, X, Target, Clock, Zap, UserCircle,
  AlertTriangle, Store, UserRound, MessageSquareHeart,
} from 'lucide-react';
import { toast } from 'sonner';
import { ApiError } from '@/app/api/apiClient';
import { isEditConflict, showEditConflict } from '@/app/lib/editConflict';
import { createLeadOrOfferDuplicate } from './leads/createLeadOrOfferDuplicate';
import AppHeader from '@/app/components/AppHeader';
import PageHero, { heroPrimary, heroSecondary, type PageStat } from '@/app/components/PageHero';
import { DuplicateMerge, LEAD_DUPLICATES } from '@/app/components/duplicates';
import {
  RecordList, RecordTable, ViewSwitcher, ViewTransition, columnChoices, gridDensity, useViewPreference,
  type RecordColumn,
} from '@/app/components/views';
import { Checkbox } from '@/app/components/ui/checkbox';
import { PageEnter } from '@/app/components/motion/PageEnter';
import { LeadsListSkeleton } from './leads/components/LeadsListSkeleton';
import DataPagination from '@/app/components/DataPagination';
import { MAIN_CONTENT_ID } from '@/app/components/SkipLink';
import {
  getLeads,
  getLeadById,
  updateLead,
  assignLead,
  deleteLead,
  getCompanies,
  getContacts,
  getDeals,
  getPipelines,
  convertLead,
  getActivitiesByLead,
  getActivitiesByLeadIds,
  createActivity,
  setLeadReferral,
  messages,
  readFlexParams,
  hasFlexFilters,
  type ConvertLeadRequest,
} from '@/app/api';
import { FlexFilterBar } from '@/app/components/flex/FlexFilterBar';
import { SavedViewsMenu } from '@/app/components/flex/SavedViewsMenu';
import { BulkTagButton } from '@/app/components/flex/BulkTagDialog';
import { useFlexColumns } from '@/app/components/flex/useFlexColumns';
import { flexExportColumns, NO_FLEX_COLUMNS } from '@/app/lib/flexExport';
import {
  useAllLeads, useLeadSources, useLeadStatuses, useLeadStats, useLeadsPage, useOrgMembers,
} from '@/app/hooks/queries';
import { LoadFailed } from '@/app/components/LoadFailed';
import type { Lead, LeadKind, Company, Contact, Deal, DealStage, LeadStatus, LeadSource, Pipeline, Activity } from '@/app/api/types';
import { recordHref } from '@/app/hooks/useDocumentTitle';
import { orgCan, PERMISSION, type OrgMemberDto } from '@/app/api/organizations';
import { relationshipLabel } from '@/app/api/relationships';
import { bulkUpdateLeads } from '@/app/api/leadOps';
import { getCurrentUser, type AuthUser } from '@/app/lib/auth';
import { csvCell } from '@/app/lib/exportCsv';
import { useCsvSeparator } from '@/app/hooks/useCsvSeparator';
import { useOrg } from '@/app/contexts/OrgContext';
import { Button } from '@/app/components/ui/button';
import { Input } from '@/app/components/ui/input';
import { Label } from '@/app/components/ui/label';
import {
  Dialog,
  DialogContent,
  DialogTitle,
} from '@/app/components/ui/dialog';
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from '@/app/components/ui/select';

// Import extracted components from leads folder
import { AddLeadDialog } from './leads/AddLeadDialog';
import { ConvertWelcomeChoice, WelcomeConfirmDialog, WelcomeProgressDialog, draftFrom, toPreviewRequest, toStartRequest, welcomeLanguageProblem, type WelcomeDraft } from '@/app/components/onboarding';
import { getOnboardingSettings, type OnboardingSettings, type StartOnboardingRequest } from '@/app/api/onboarding';
import { StatusFilterMultiSelect } from './leads/components/StatusFilterMultiSelect';
import { BulkActionsBar } from './leads/components/BulkActionsBar';
import { QuickAddLeadDialog, type QuickLeadInput } from './leads/components/QuickAddLeadDialog';
import type { QuickLogPayload } from './leads/components/QuickLogPopover';
import { activityTime } from '@/app/lib/activityFacts';
import { LeadGalleryCard } from './leads/LeadGalleryCard';
import { LeadAvatar } from './leads/components/LeadAvatar';
import { useLeadStatusSync } from './leads/useLeadStatusSync';
import {
  SalesTrackerFilters,
  SalesTrackerFiltersHeader,
  SalesTrackerFilterChips,
  EMPTY_SALES_TRACKER_FILTERS,
  activeSalesTrackerFilterCount,
  type SalesTrackerFilterState,
} from './leads/components/SalesTrackerFilters';
import { SalesTrackerPanel } from './leads/salesTracker/SalesTrackerPanel';
import { LeadNewsletterButton } from './leads/newsletter/LeadNewsletterButton';
import { leadToTrackedRow } from './leads/leadTrackerMap';
import {
  declineStage,
  daysContractOutstanding,
} from './salesTracker/computed';
import { LeadAssignmentMigrationDialog } from './leads/components/LeadAssignmentMigrationDialog';
import { LeadReferralMigrationDialog } from './leads/components/LeadReferralMigrationDialog';
import { FALLBACK_STATUSES, FALLBACK_SOURCES, EMPTY_LEAD_FORM, STATUS_BADGE_COLORS } from './leads/config';
import { leadEditForm, useFreshLeadOnOpen } from './leads/useFreshLeadOnOpen';
import { leadFormProblem, leadProfilePayload, quickInputToForm } from './leads/leadFormPayload';
import { useModules } from '@/app/hooks/useModules';
import { convertRecipient, establishmentSummary, establishmentTypeLabel, leadKindOf, useLeadKinds } from '@/app/lib/leadKinds';
import { QUALIFIED_OR_BEYOND, statusIn } from './leads/leadStatusSync';
import { findStatusFixes } from './leads/bulkStatusReconcile';
import StatusReconcileDialog from './leads/components/StatusReconcileDialog';
import { isValidGuid } from './leads/utils';
import { loadLeadAssignments, saveLeadAssignments } from './leads/leadAssignmentStore';
import { matchesLeadSearch } from './leads/leadText';
import type { LeadForm } from './leads/types';
import { usePageLoading } from '@/app/components/LoadingOverlay';
import { useMoney } from '@/app/hooks/useMoney';
import { AMOUNT_HINT, currencyOptions, parseMoneyInput } from '@/app/lib/money';
import { currentDateLocale, currentNumberLocale } from '@/app/i18n/current';
import { useT } from '@/app/i18n';
import { isReadyToConvert, parsePipeline } from './leads/leadPipeline';

const LEAD_CREATED_AT_STORAGE_KEY = 'crm.leadCreatedAt.v1';
/** Session-scoped scroll position so returning from a lead detail restores it. */
const LEAD_LIST_SCROLL_KEY = 'crm.leads.scrollY';

/** Short labels for the sort trigger so the selected value fits its box. */
const SORT_LABELS: Record<string, string> = {
  'createdAt-desc': 'Newest first',
  'createdAt-asc': 'Oldest first',
  'name-asc': 'Name A–Z',
  'name-desc': 'Name Z–A',
  'status-asc': 'Status A–Z',
  'status-desc': 'Status Z–A',
  'email-asc': 'Email A–Z',
  'email-desc': 'Email Z–A',
};

function loadLeadCreatedAtMap(): Record<string, string> {
  try {
    const raw = localStorage.getItem(LEAD_CREATED_AT_STORAGE_KEY);
    if (!raw) return {};
    const parsed = JSON.parse(raw) as Record<string, string>;
    return parsed && typeof parsed === 'object' ? parsed : {};
  } catch {
    return {};
  }
}

function saveLeadCreatedAtMap(createdAtByLeadId: Record<string, string>) {
  try {
    localStorage.setItem(LEAD_CREATED_AT_STORAGE_KEY, JSON.stringify(createdAtByLeadId));
  } catch {
    // ignore storage failures
  }
}

const NO_STATUSES: LeadStatus[] = [];
const NO_SOURCES: LeadSource[] = [];
const NO_MEMBERS: OrgMemberDto[] = [];

/** "budget:desc" from the address: an order by a custom field; null for none. */
function parseFieldSort(value: string | null): { key: string; dir: 'asc' | 'desc' } | null {
  const [key, dir] = (value ?? '').split(':');
  return key ? { key, dir: dir === 'desc' ? 'desc' : 'asc' } : null;
}

const leadIdOf = (l: Lead) => l.id;

/** A record's id, as the server takes it: not an empty or made-up value. */
const isRecordId = (v?: string | null): v is string => !!v && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(v);

/** Where a new deal on this pipeline starts: its first stage that is neither won nor lost. */
function openingStage(pipeline: Pipeline): DealStage | undefined {
  const stages = (pipeline.dealStages ?? []).slice().sort((a, b) => a.displayOrder - b.displayOrder);
  return stages.find((st) => !st.isWon && !st.isLost) ?? stages[0];
}

export default function Leads() {
  const money = useMoney();
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();
  const { currentOrg, isReadOnly: viewOnly } = useOrg();
  const { t } = useT();
  const csvSeparator = useCsvSeparator();
  // What the member's role lets them do here: work leads, delete them, export them.
  const isReadOnly = viewOnly || !orgCan(currentOrg, PERMISSION.EditRecords);
  const canDelete = !viewOnly && orgCan(currentOrg, PERMISSION.DeleteRecords);
  const canExport = orgCan(currentOrg, PERMISSION.ExportRecords);

  const searchFromUrl = searchParams.get('search') || '';
  const currentPage = Number(searchParams.get('page')) || 1;
  const pageSize = Number(searchParams.get('pageSize')) || 20;

  const [leads, setLeads] = useState<Lead[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [totalPages, setTotalPages] = useState(0);
  const [companies, setCompanies] = useState<Company[]>([]);
  const [contacts, setContacts] = useState<Contact[]>([]);
  // The org's statuses and sources, read once per workspace through the shared cache.
  const statusesQuery = useLeadStatuses();
  const leadStatuses: LeadStatus[] = statusesQuery.data ?? NO_STATUSES;
  // Gate auto status sync until the org's real status list has arrived —
  // FALLBACK_STATUSES is handed out synchronously and may not match this org. An
  // empty list means FALLBACK_STATUSES are on screen, so it does not open the gate.
  const statusesLoaded = leadStatuses.length > 0;
  // "Not loaded" has two causes and only one of them ever resolves. An org with
  // no statuses configured (or a failing request) leaves the gate shut forever,
  // and every pipeline edit then skipped the status write in total silence —
  // which reads as the whole feature being broken. Told apart so the UI can say
  // which of the two it is.
  const statusesUnavailable = !statusesQuery.isPending && leadStatuses.length === 0;
  const leadSources: LeadSource[] = useLeadSources().data ?? NO_SOURCES;
  // `loading` is only the first load: it blanks the list for the skeleton and holds
  // the full-page overlay. Every later read (each debounced search keystroke, a
  // page change, a save) used to do the same — the page dimmed and the list
  // vanished while typing. Those keep the list on screen and show `refreshing`
  // instead. A workspace switch mounts the page afresh (WorkspaceOutlet).
  const [loading, setLoading] = useState(true);
  const [searchQuery, setSearchQuery] = useState(searchFromUrl);
  const [debouncedSearch, setDebouncedSearch] = useState(searchFromUrl);
  
  const [dialogOpen, setDialogOpen] = useState(false);
  const [editingLead, setEditingLead] = useState<Lead | null>(null);
  const [form, setForm] = useState<LeadForm>(EMPTY_LEAD_FORM);
  const [saving, setSaving] = useState(false);
  const [convertDialogLead, setConvertDialogLead] = useState<Lead | null>(null);
  const [convertForm, setConvertForm] = useState<ConvertLeadRequest>({
    createContact: true,
    createDeal: false,
    dealName: '',
    dealValue: '',
    dealStage: 'Qualification',
    pipelineId: undefined,
    dealStageId: undefined,
    createNewCompany: false,
    newCompanyName: '',
    existingCompanyId: undefined,
    existingContactId: undefined,
    existingDealId: undefined,
  });
  const [convertOptions, setConvertOptions] = useState<{ contacts: Contact[]; deals: Deal[]; pipelines: Pipeline[] }>({ contacts: [], deals: [], pipelines: [] });
  const [convertOptionsLoading, setConvertOptionsLoading] = useState(false);
  const [converting, setConverting] = useState(false);
  // The welcome that can go with a conversion into a deal (see Welcome & portal).
  const modules = useModules();
  const [onboardingSettings, setOnboardingSettings] = useState<OnboardingSettings | null>(null);
  const [welcome, setWelcome] = useState<WelcomeDraft>(() => draftFrom(null));
  const [welcomeConfirm, setWelcomeConfirm] = useState(false);
  const [welcomeProgress, setWelcomeProgress] = useState<{ dealId: string; name: string; request: StartOnboardingRequest } | null>(null);

  // Detail modal state
  const orgMembers: OrgMemberDto[] = useOrgMembers().data ?? NO_MEMBERS;
  const [currentUser, setCurrentUser] = useState<AuthUser | null>(null);

  // Multi-select for bulk actions
  const [selectedIds, setSelectedIds] = useState<Set<string>>(() => new Set());
  const [bulkBusy, setBulkBusy] = useState(false);

  // Search input ref so the `/` shortcut can focus it
  const searchInputRef = useRef<HTMLInputElement | null>(null);

  // Quick-add lead modal (single-page form; full wizard remains available)
  const [quickAddOpen, setQuickAddOpen] = useState(false);

  // Filter & Sort state.
  // Initial values are seeded from the URL so that navigating away (e.g. to a
  // lead detail page) and back preserves the user's filters. The matching
  // useEffect below writes any state change back into the URL.
  const [filterStatuses, setFilterStatuses] = useState<string[]>(() => {
    const raw = new URLSearchParams(window.location.search).get('statuses');
    return raw ? raw.split(',').map((s) => s.trim()).filter(Boolean) : [];
  });
  const [filterSource, setFilterSource] = useState<string>(() => {
    return new URLSearchParams(window.location.search).get('source') ?? 'all';
  });
  const [filterConverted, setFilterConverted] = useState<'all' | 'converted' | 'active'>(() => {
    const v = new URLSearchParams(window.location.search).get('converted');
    return v === 'all' || v === 'converted' || v === 'active' ? v : 'active';
  });
  // People or establishments: a choice only where the workspace has both.
  const leadKinds = useLeadKinds();
  const [filterKindChosen, setFilterKind] = useState<'all' | LeadKind>(() => {
    const v = new URLSearchParams(window.location.search).get('kind');
    return v === 'person' || v === 'establishment' ? v : 'all';
  });
  const filterKind = leadKinds.choose ? filterKindChosen : 'all';
  // 'all' (no filter), 'me' (current user), 'unassigned', or an org member's userId.
  const [filterAssignment, setFilterAssignment] = useState<string>(() => {
    const v = new URLSearchParams(window.location.search).get('assignment');
    return v && v.length > 0 ? v : 'all';
  });
  const [sortField, setSortField] = useState<'name' | 'email' | 'status' | 'createdAt'>(() => {
    const v = new URLSearchParams(window.location.search).get('sort');
    return v === 'name' || v === 'email' || v === 'status' || v === 'createdAt' ? v : 'createdAt';
  });
  const [sortDirection, setSortDirection] = useState<'asc' | 'desc'>(() => {
    return new URLSearchParams(window.location.search).get('dir') === 'asc' ? 'asc' : 'desc';
  });
  // Conditions on tags and custom fields, and an order by a custom field, live in the address.
  const flexKey = searchParams.toString();
  const flex = useMemo(() => readFlexParams(new URLSearchParams(flexKey)), [flexKey]);
  const cfSortParam = searchParams.get('cfSort');
  const fieldSort = useMemo(() => parseFieldSort(cfSortParam), [cfSortParam]);
  const [showFilters, setShowFilters] = useState(false);
  const [exporting, setExporting] = useState(false);
  // Sales-tracker filter axes (Excel-parity). Serialised into the URL under
  // `st.*` so refreshes / shared links preserve the tracker filters.
  const [salesFilters, setSalesFilters] = useState<SalesTrackerFilterState>(() => {
    const params = new URLSearchParams(window.location.search);
    const v = <K extends keyof SalesTrackerFilterState>(key: K): string =>
      params.get(`st.${key}`) ?? EMPTY_SALES_TRACKER_FILTERS[key];
    return {
      outreachStatus: v('outreachStatus'),
      meetingScheduled: v('meetingScheduled'),
      contractSent: v('contractSent'),
      contractSigned: v('contractSigned'),
      depositPaid: v('depositPaid'),
      declineStage: v('declineStage'),
      overdue: v('overdue'),
    };
  });

  const patchSalesFilters = useCallback(
    (patch: Partial<SalesTrackerFilterState>) => setSalesFilters((prev) => ({ ...prev, ...patch })),
    [],
  );
  const activeSalesFilterCount = activeSalesTrackerFilterCount(salesFilters);
  const [leadAssignments, setLeadAssignments] = useState<Record<string, string>>(() => loadLeadAssignments());
  const [leadCreatedAtMap, setLeadCreatedAtMap] = useState<Record<string, string>>(() => loadLeadCreatedAtMap());
  const [pageActivities, setPageActivities] = useState<Map<string, Activity[]>>(new Map());

  const statusOptions = leadStatuses.length > 0 ? leadStatuses : FALLBACK_STATUSES.map((name) => ({ id: name, name, organizationId: '', displayOrder: 0 }));

  /**
   * The statuses in THIS org's list that mean "qualified or beyond".
   *
   * The Qualified stat card used to filter on the literal string 'Qualified'.
   * That status no longer exists, so the card showed a real count and then
   * filtered to nothing when clicked — visibly contradicting itself. Intersecting
   * the shared definition with the org's own list keeps it working on either
   * vocabulary and guarantees we never filter by a status the org does not have.
   */
  const [reconcileOpen, setReconcileOpen] = useState(false);

  /**
   * Drift on the leads currently loaded. Cheap, and its only job is discovery:
   * the dialog rescans EVERY lead, because this page is paginated and a banner
   * that only knew about page one would understate the problem.
   */
  const pageStatusFixes = useMemo(
    () => findStatusFixes({ leads, statusOptions, statusesLoaded }),
    // eslint-disable-next-line react-hooks/exhaustive-deps -- statusOptions is derived from leadStatuses
    [leads, leadStatuses, statusesLoaded],
  );

  const qualifiedStatusNames = useMemo(
    () => statusOptions.filter((s) => statusIn(s.name, QUALIFIED_OR_BEYOND)).map((s) => s.name),
    // eslint-disable-next-line react-hooks/exhaustive-deps -- derived from leadStatuses
    [leadStatuses],
  );

  // The figure counts every vocabulary the stat uses, including a lead still
  // marked "Qualified" after the org list moved on. The filter has to use that
  // same set, or the button turns on and the list goes empty.
  const qualifiedFilterNames = useMemo(() => {
    const names = new Set(qualifiedStatusNames);
    for (const name of QUALIFIED_OR_BEYOND) names.add(name);
    return [...names];
  }, [qualifiedStatusNames]);

  // Keeps lead.status honest as pipeline steps change from the list cards.
  const statusSync = useLeadStatusSync({
    statusOptions: useMemo(
      () => statusOptions.map((s) => ({ id: s.id, name: s.name, displayOrder: s.displayOrder })),
      // eslint-disable-next-line react-hooks/exhaustive-deps -- derived from leadStatuses
      [leadStatuses],
    ),
    statusesLoaded,
    statusesUnavailable,
  });
  const sourceOptions = leadSources.length > 0 ? leadSources : FALLBACK_SOURCES.map((name) => ({ id: name, name, organizationId: '', displayOrder: 0 }));
  // The newsletter's chips: the workspace's own statuses in its order, and its sources.
  const newsletterStatuses = useMemo(
    () => (leadStatuses.length > 0 ? leadStatuses.slice().sort((a, b) => a.displayOrder - b.displayOrder).map((s) => s.name) : FALLBACK_STATUSES),
    [leadStatuses],
  );
  const newsletterSources = useMemo(
    () => (leadSources.length > 0 ? leadSources.map((s) => s.name) : FALLBACK_SOURCES),
    [leadSources],
  );

  // Debounce search input
  useEffect(() => {
    const timer = setTimeout(() => {
      setDebouncedSearch(searchQuery);
    }, 300);
    return () => clearTimeout(timer);
  }, [searchQuery]);

  // Update URL when debounced search changes. Reset to page 1 only when the
  // search value actually changed — not on unrelated URL updates (e.g. clicking
  // a page), which would otherwise snap the user back to page 1.
  const prevSearchRef = useRef<string | null>(null);
  useEffect(() => {
    const searchChanged = prevSearchRef.current !== null && prevSearchRef.current !== debouncedSearch;
    prevSearchRef.current = debouncedSearch;
    setSearchParams(
      (prev) => {
        const params = new URLSearchParams(prev);
        if (debouncedSearch) {
          params.set('search', debouncedSearch);
        } else {
          params.delete('search');
        }
        if (searchChanged) params.set('page', '1');
        return params.toString() === prev.toString() ? prev : params;
      },
      { replace: true }
    );
  }, [debouncedSearch, setSearchParams]);

  // Reset to page 1 when filters / sort change, and mirror the values into the
  // URL so navigating away and back preserves them (and so any URL is shareable).
  // Page is reset only when a filter actually changes (tracked via a signature
  // ref) so this effect re-running for other reasons can't clobber pagination.
  const prevFilterSigRef = useRef<string | null>(null);
  useEffect(() => {
    const sig = JSON.stringify([filterStatuses, filterSource, filterConverted, filterAssignment, filterKind, sortField, sortDirection, salesFilters]);
    const filtersChanged = prevFilterSigRef.current !== null && prevFilterSigRef.current !== sig;
    prevFilterSigRef.current = sig;
    setSearchParams(
      (prev) => {
        const params = new URLSearchParams(prev);
        if (filtersChanged) params.set('page', '1');
        if (filterStatuses.length > 0) params.set('statuses', filterStatuses.join(','));
        else params.delete('statuses');
        if (filterSource && filterSource !== 'all') params.set('source', filterSource);
        else params.delete('source');
        if (filterConverted !== 'active') params.set('converted', filterConverted);
        else params.delete('converted');
        if (filterAssignment !== 'all') params.set('assignment', filterAssignment);
        else params.delete('assignment');
        if (filterKind !== 'all') params.set('kind', filterKind);
        else params.delete('kind');
        if (sortField !== 'createdAt') params.set('sort', sortField);
        else params.delete('sort');
        if (sortDirection !== 'desc') params.set('dir', sortDirection);
        else params.delete('dir');
        // Mirror sales-tracker filters into the URL under `st.*` keys.
        (Object.keys(EMPTY_SALES_TRACKER_FILTERS) as (keyof SalesTrackerFilterState)[]).forEach((key) => {
          const value = salesFilters[key];
          if (value && value !== 'all') params.set(`st.${key}`, value);
          else params.delete(`st.${key}`);
        });
        return params.toString() === prev.toString() ? prev : params;
      },
      { replace: true }
    );
  }, [filterStatuses, filterSource, filterConverted, filterAssignment, filterKind, sortField, sortDirection, salesFilters, setSearchParams]);

  // Browser back/forward or opening a shared link: align committed search with the URL.
  // Compare against a ref so this effect fires only on external URL changes — depending on
  // `debouncedSearch` would make it run before `setSearchParams` had a chance to commit, and
  // the stale `searchParams` closure would reset the user's typing.
  const debouncedSearchRef = useRef(debouncedSearch);
  useEffect(() => {
    debouncedSearchRef.current = debouncedSearch;
  }, [debouncedSearch]);
  useEffect(() => {
    const fromUrl = searchParams.get('search') || '';
    if (fromUrl === debouncedSearchRef.current) return;
    setDebouncedSearch(fromUrl);
    setSearchQuery(fromUrl);
  }, [searchParams]);

  const mergeLeadsWithLocalData = useCallback(
    (rawLeads: Lead[], contactsById: Map<string, Contact>): Lead[] => {
      const assignments = loadLeadAssignments();
      const createdAtByLeadId = loadLeadCreatedAtMap();
      let createdAtChanged = false;
      setLeadAssignments(assignments);

      const merged = rawLeads.map((lead) => {
        const resolvedCreatedAt = lead.createdAtUtc || createdAtByLeadId[lead.id];
        if (!resolvedCreatedAt) {
          createdAtByLeadId[lead.id] = new Date().toISOString();
          createdAtChanged = true;
        }
        return {
          ...lead,
          createdAtUtc: resolvedCreatedAt || createdAtByLeadId[lead.id],
          // The server is the source of truth for assignment (shared across the
          // whole org). The local map is only a fallback for demo mode / older
          // assignments made before the backend persisted them.
          assignedToId: lead.assignedToId ?? assignments[lead.id],
          // The referrer is saved on the lead. The name comes with it; the loaded
          // contacts fill it in when an older response left it out.
          referredByContactName: lead.referredByContactName
            ?? (lead.referredByContactId ? contactsById.get(lead.referredByContactId)?.name : undefined),
        };
      });

      if (createdAtChanged) saveLeadCreatedAtMap(createdAtByLeadId);
      setLeadCreatedAtMap(createdAtByLeadId);
      return merged;
    },
    [],
  );

  // Only "Assigned to me" needs the signed-in user. Keeping that out of the
  // dependency list when another filter is active stops the list from refetching
  // the moment the user object arrives.
  const assignmentUserId = filterAssignment === 'me' ? currentUser?.id : undefined;

  const applyAssignmentFilter = useCallback(
    (list: Lead[]) => {
      if (filterAssignment === 'all') return list;
      if (filterAssignment === 'unassigned') {
        return list.filter((l) => !l.assignedToId);
      }
      // 'me' resolves to the current user's id; any other value is treated as a userId.
      const targetUserId = filterAssignment === 'me' ? assignmentUserId : filterAssignment;
      if (!targetUserId) return list;
      return list.filter((l) => l.assignedToId === targetUserId);
    },
    [filterAssignment, assignmentUserId],
  );

  // Lead-pipeline filter — applied against each lead's server pipelineState.
  const applySalesTrackerFilter = useCallback(
    (list: Lead[]) => {
      if (activeSalesFilterCount === 0) return list;
      return list.filter((l) => {
        const ex = leadToTrackedRow(l);
        if (salesFilters.outreachStatus !== 'all' && ex.outreachStatus !== salesFilters.outreachStatus) return false;
        if (salesFilters.meetingScheduled !== 'all' && ex.meetingScheduled !== salesFilters.meetingScheduled) return false;
        if (salesFilters.contractSent !== 'all' && ex.contractSent !== salesFilters.contractSent) return false;
        if (salesFilters.contractSigned !== 'all' && ex.contractSigned !== salesFilters.contractSigned) return false;
        if (salesFilters.depositPaid !== 'all' && ex.depositPaid !== salesFilters.depositPaid) return false;
        if (salesFilters.declineStage !== 'all') {
          const stage = declineStage(ex);
          if (salesFilters.declineStage === 'any') {
            if (stage === '') return false;
          } else if (stage !== salesFilters.declineStage) {
            return false;
          }
        }
        if (salesFilters.overdue !== 'all') {
          const days = daysContractOutstanding(ex);
          if (days == null) return false;
          if (salesFilters.overdue === 'over30' && days < 30) return false;
          if (salesFilters.overdue === 'over14' && days < 14) return false;
        }
        return true;
      });
    },
    [activeSalesFilterCount, salesFilters],
  );

  const applyClientLeadFilters = useCallback(
    (list: Lead[]) => {
      let result = [...list];
      // Through `matchesLeadSearch` rather than inline: this filter threw
      // "Cannot read properties of undefined (reading 'toLowerCase')" in
      // production during an API outage, because it trusted name and email to be
      // present. They are declared required, but that is a claim about data the
      // server controls, and a search box must not be able to crash the list.
      if (debouncedSearch.trim()) {
        result = result.filter((l) => matchesLeadSearch(l, debouncedSearch));
      }
      if (filterStatuses.length > 0) result = result.filter((l) => filterStatuses.includes(l.status));
      if (filterSource !== 'all') result = result.filter((l) => l.source === filterSource);
      if (filterConverted === 'converted') result = result.filter((l) => l.isConverted);
      else if (filterConverted === 'active') result = result.filter((l) => !l.isConverted);
      if (filterKind !== 'all') result = result.filter((l) => leadKindOf(l) === filterKind);

      const toSortableTimestamp = (value?: string) => {
        if (!value) return Number.NEGATIVE_INFINITY;
        const ts = Date.parse(value);
        return Number.isNaN(ts) ? Number.NEGATIVE_INFINITY : ts;
      };
      result.sort((a, b) => {
        let comparison = 0;
        switch (sortField) {
          case 'name':
            comparison = a.name.localeCompare(b.name, undefined, { sensitivity: 'base' });
            break;
          case 'email':
            comparison = a.email.localeCompare(b.email, undefined, { sensitivity: 'base' });
            break;
          case 'status':
            comparison = a.status.localeCompare(b.status, undefined, { sensitivity: 'base' });
            break;
          case 'createdAt':
            comparison = toSortableTimestamp(a.createdAtUtc) - toSortableTimestamp(b.createdAtUtc);
            break;
        }
        if (comparison === 0) {
          comparison = a.name.localeCompare(b.name, undefined, { sensitivity: 'base' });
        }
        return sortDirection === 'asc' ? comparison : -comparison;
      });
      return result;
    },
    [debouncedSearch, filterStatuses, filterSource, filterConverted, filterKind, sortField, sortDirection],
  );

  const activityRequestRef = useRef(0);
  const contactsRef = useRef(contacts);
  contactsRef.current = contacts;

  const loadPageActivities = useCallback(async (leadIds: string[]) => {
    const requestId = ++activityRequestRef.current;
    if (!leadIds.length) {
      setPageActivities(new Map());
      return;
    }
    try {
      const list = await getActivitiesByLeadIds(leadIds);
      if (requestId !== activityRequestRef.current) return;
      const map = new Map<string, Activity[]>();
      for (const id of leadIds) map.set(id, []);
      for (const activity of list) {
        if (!activity.leadId) continue;
        const bucket = map.get(activity.leadId);
        if (bucket) bucket.push(activity);
      }
      for (const bucket of map.values()) {
        bucket.sort((x, y) => Date.parse(activityTime(y)) - Date.parse(activityTime(x)));
      }
      setPageActivities(map);
    } catch {
      if (requestId === activityRequestRef.current) setPageActivities(new Map());
    }
  }, []);

  const ensureCompaniesAndContacts = useCallback(async () => {
    if (companies.length > 0 && contacts.length > 0) return;
    try {
      const [companiesData, contactsData] = await Promise.all([getCompanies(), getContacts()]);
      setCompanies(companiesData ?? []);
      setContacts(contactsData ?? []);
    } catch {
      // dialogs can still open without full lists
    }
  }, [companies.length, contacts.length]);

  // The list and the figures above it, through the shared cache: keyed by workspace
  // and by what is asked, so an older search's answer can never land over a newer
  // one's (its request is cancelled instead), and read again after a save that
  // changes leads. The paged API takes a single status. When the user picks more
  // than one status, filters by assignment, or applies a sales-tracker axis (all
  // client-side data), every lead is read and filtered here instead.
  const useClientMode =
    filterAssignment !== 'all'
    || filterStatuses.length > 1
    || activeSalesFilterCount > 0;
  const pageParams = useMemo(() => ({
    page: currentPage,
    pageSize,
    search: debouncedSearch || undefined,
    status: filterStatuses.length === 1 ? filterStatuses[0] : undefined,
    source: filterSource !== 'all' ? filterSource : undefined,
    converted: filterConverted,
    kind: filterKind,
    sortBy: fieldSort ? `cf:${fieldSort.key}` as const : sortField,
    sortDir: fieldSort ? fieldSort.dir : sortDirection,
    flex,
  }), [currentPage, pageSize, debouncedSearch, filterStatuses, filterSource, filterConverted, filterKind, sortField, sortDirection, fieldSort, flex]);
  const pageQuery = useLeadsPage(pageParams, !useClientMode);
  const allLeadsQuery = useAllLeads(useClientMode);
  const listQuery = useClientMode ? allLeadsQuery : pageQuery;
  const statsQuery = useLeadStats();
  const leadStats = statsQuery.data ?? null;
  // Rows have been on screen at least once (set by the effect that lays them out below).
  const rowsShownOnce = useRef(false);
  // Nothing read yet for this view, no failure to say, and no earlier rows to keep on
  // screen: the list is on its way. Worked out here, in the render, and not only by that
  // effect, which runs after the render it follows. In between, a search typed after a
  // failed first read showed the empty list, which reads as the first-day screen.
  const awaitingFirstRows = listQuery.data === undefined && !listQuery.isError && !rowsShownOnce.current;
  const listLoading = loading || awaitingFirstRows;
  usePageLoading(listLoading);
  const refreshing = !listLoading && listQuery.isFetching;
  /** Read the list and its figures again now, where nothing announced a save (a reload asked for). */
  const fetchLeads = useCallback(async () => {
    await Promise.all([listQuery.refetch(), statsQuery.refetch()]);
  }, [listQuery, statsQuery]);

  // The rows on screen, from what was read: the legacy browser maps merged in, and in
  // client mode the filters, order and page applied here.
  useEffect(() => {
    const data = listQuery.data;
    if (data === undefined) {
      // Nothing read yet for this view. A failure is said in place of the list. Until a
      // first list has been shown there are no rows to keep on screen, so a read on its
      // way (a search typed after a failure) shows the skeleton: the empty list there
      // read as the first-day screen, telling a team with leads it had none.
      if (!rowsShownOnce.current) setLoading(!listQuery.isError);
      return;
    }
    rowsShownOnce.current = true;
    const contactsById = new Map(contactsRef.current.map((c) => [c.id, c]));
    let pageItems: Lead[];
    let count: number;
    let pages: number;
    if (Array.isArray(data)) {
      let merged = mergeLeadsWithLocalData(data, contactsById);
      merged = applyClientLeadFilters(merged);
      merged = applyAssignmentFilter(merged);
      merged = applySalesTrackerFilter(merged);
      count = merged.length;
      pages = Math.ceil(count / pageSize) || 0;
      const start = (currentPage - 1) * pageSize;
      pageItems = merged.slice(start, start + pageSize);
    } else {
      pageItems = mergeLeadsWithLocalData(data.items, contactsById);
      count = data.totalCount;
      pages = data.totalPages;
    }
    setLeads(pageItems);
    setTotalCount(count);
    setTotalPages(pages);
    // If URL page is past the end (e.g. after deletes), jump to last page
    if (pages > 0 && currentPage > pages) {
      setSearchParams((prev) => {
        const params = new URLSearchParams(prev);
        params.set('page', String(pages));
        return params;
      }, { replace: true });
    }
    // Interactions fill in after the cards are visible.
    void loadPageActivities(pageItems.map((l) => l.id));
    setLoading(false);
  }, [
    listQuery.data,
    listQuery.isError,
    currentPage,
    pageSize,
    setSearchParams,
    mergeLeadsWithLocalData,
    applyClientLeadFilters,
    applyAssignmentFilter,
    applySalesTrackerFilter,
    loadPageActivities,
  ]);

  // Restore a stored list scroll position once the rows have rendered.
  // One-shot per mount; clears the stored value.
  const scrollRestoredRef = useRef(false);
  useEffect(() => {
    if (loading || scrollRestoredRef.current || leads.length === 0) return;
    let y: number | null = null;
    try {
      const raw = sessionStorage.getItem(LEAD_LIST_SCROLL_KEY);
      if (raw != null) { y = parseInt(raw, 10); sessionStorage.removeItem(LEAD_LIST_SCROLL_KEY); }
    } catch { /* ignore */ }
    if (y == null || Number.isNaN(y)) return;
    scrollRestoredRef.current = true;
    const top = y;
    // Two rAFs so the list has painted and has its full height before scrolling.
    requestAnimationFrame(() => requestAnimationFrame(() => window.scrollTo({ top, behavior: 'auto' })));
  }, [loading, leads]);

  const handlePageChange = (page: number) => {
    const params = new URLSearchParams(searchParams);
    params.set('page', String(page));
    setSearchParams(params);
  };

  const handlePageSizeChange = (newPageSize: number) => {
    const params = new URLSearchParams(searchParams);
    params.set('pageSize', String(newPageSize));
    params.set('page', '1');
    setSearchParams(params);
  };

  // Get current user once for activity logging.
  useEffect(() => {
    setCurrentUser(getCurrentUser());
  }, []);

  /** Leads for the current page (search/filter/sort applied server-side, except assignment filter). */
  const filteredLeads = leads;

  // Index org members by id once per render so each card's assignee lookup is O(1).
  const orgMembersById = useMemo(
    () => new Map(orgMembers.map((m) => [m.userId, m])),
    [orgMembers],
  );

  // Count active filters — includes each sales-tracker axis so the badge
  // on the "Filters" button reflects the true number applied.
  const activeFilterCount = [
    filterStatuses.length > 0,
    filterSource !== 'all',
    filterConverted !== 'all',
    filterAssignment !== 'all',
    filterKind !== 'all',
  ].filter(Boolean).length + activeSalesFilterCount;

  // Clear all filters
  const clearFilters = () => {
    setFilterStatuses([]);
    setFilterSource('all');
    setFilterConverted('all');
    setFilterAssignment('all');
    setFilterKind('all');
    setSalesFilters(EMPTY_SALES_TRACKER_FILTERS);
    setSearchQuery('');
  };

  const formatIsoDate = (value?: string) => {
    if (!value) return '';
    const date = new Date(value);
    return Number.isNaN(date.getTime()) ? '' : date.toISOString();
  };

  const handleExportLeads = async () => {
    setExporting(true);
    try {
      await ensureCompaniesAndContacts();
      const allLeads = await getLeads();
      if (!allLeads.length) {
        toast.info('No leads to export');
        return;
      }

      const headers = [
        'Id',
        'Name',
        'Email',
        'Phone',
        'Referred By',
        'Relationships',
        'Company',
        'Source',
        'Status',
        'Lead Score',
        'Lifecycle Stage',
        'Converted',
        'Created At',
        'Last Contacted At',
        'Converted At',
        'Description',
      ];
      // An establishment's own columns, where the workspace has establishments (or kept some
      // from before): a people-only export reads as it always did.
      const withPlaces = leadKinds.establishments || allLeads.some((l) => leadKindOf(l) === 'establishment');
      if (withPlaces) {
        headers.push(
          'Kind', 'Establishment Type', 'Address', 'Postal Code', 'City', 'Country', 'Website', 'Seats',
          'Contact Person', 'Contact Person Role', 'Contact Person Email', 'Contact Person Phone',
        );
      }

      // The workspace's own fields and the leads' tags, after the lead's own columns. Without
      // them the file is still written, and the person is told what it lacks.
      let exportFlex = NO_FLEX_COLUMNS;
      try {
        exportFlex = await flexExportColumns('lead', allLeads.map((l) => l.id));
      } catch {
        toast.warning('The custom fields and tags could not be read: the file has the leads without them.');
      }
      headers.push(...exportFlex.headers);

      const rows = allLeads.map((lead) => [
        lead.id,
        lead.name,
        lead.email,
        lead.phone ?? '',
        lead.referredByContactName ?? (lead.referredByContactId ? contacts.find((c) => c.id === lead.referredByContactId)?.name : '') ?? '',
        (lead.relationships ?? []).map((r) => `${relationshipLabel(r.type)}: ${r.relatedContactName}`).join('; '),
        lead.companyId ? companyName(lead) : '',
        lead.source ?? '',
        lead.status,
        lead.leadScore ?? '',
        lead.lifecycleStage ?? '',
        lead.isConverted ? 'Yes' : 'No',
        formatIsoDate(lead.createdAtUtc),
        formatIsoDate(lead.lastContactedAt),
        formatIsoDate(lead.convertedAtUtc),
        lead.description ?? '',
        ...(withPlaces
          ? [
            leadKindOf(lead) === 'establishment' ? 'Establishment' : 'Person',
            lead.establishmentType ? establishmentTypeLabel(lead.establishmentType) : '',
            lead.addressLine ?? '',
            lead.postalCode ?? '',
            lead.city ?? '',
            lead.country ?? '',
            lead.website ?? '',
            lead.seats ?? '',
            lead.contactPersonName ?? '',
            lead.contactPersonRole ?? '',
            lead.contactPersonEmail ?? '',
            lead.contactPersonPhone ?? '',
          ]
          : []),
        ...exportFlex.cells(lead.id),
      ]);

      // The shared cell encoder: names and descriptions arrive from the public form
      // and the webhook, and one starting with "=" must not run as a formula.
      const csvContent = [
        headers.map((header) => csvCell(header, csvSeparator)).join(csvSeparator),
        ...rows.map((row) => row.map((cell) => csvCell(cell, csvSeparator)).join(csvSeparator)),
      ].join('\n');

      const csvWithBom = `\uFEFF${csvContent}`;
      const blob = new Blob([csvWithBom], { type: 'text/csv;charset=utf-8;' });
      const url = URL.createObjectURL(blob);
      const timestamp = new Date().toISOString().slice(0, 10);
      const link = document.createElement('a');
      link.href = url;
      link.download = `leads-${timestamp}.csv`;
      document.body.appendChild(link);
      link.click();
      document.body.removeChild(link);
      URL.revokeObjectURL(url);
      toast.success(`Exported ${allLeads.length} leads`);
    } catch {
      toast.error('Failed to export leads');
    } finally {
      setExporting(false);
    }
  };

  // Primary entry point opens the streamlined Quick Add modal.
  const openCreate = () => {
    void ensureCompaniesAndContacts();
    setEditingLead(null);
    setForm(EMPTY_LEAD_FORM);
    setQuickAddOpen(true);
  };

  // Open the full multi-step editor, optionally prefilled with what the user
  // already typed in Quick Add.
  const openFullEditor = (prefill?: QuickLeadInput) => {
    void ensureCompaniesAndContacts();
    setEditingLead(null);
    setForm(prefill ? quickInputToForm(prefill) : EMPTY_LEAD_FORM);
    setDialogOpen(true);
  };

  // Persist a lead from the Quick Add modal using the same handlers as the wizard.
  const handleQuickAddSubmit = async (input: QuickLeadInput) => {
    const onAdded = async () => {
      toast.success('Lead added');
    };
    try {
      const created = await createLeadOrOfferDuplicate({
        ...input,
        companyId: input.companyId && isValidGuid(input.companyId) ? input.companyId : undefined,
      }, onAdded);
      // Keep the dialog open on a duplicate, so "Create anyway" or a new email are both one step away.
      if (created === 'offered') return false;
      if (!created) {
        toast.error('Failed to create lead');
        return false;
      }
      await onAdded();
      return true;
    } catch (err) {
      toast.error(err instanceof Error && err.message ? err.message : 'Failed to create lead');
      return false;
    }
  };

  const openConvert = (lead: Lead) => {
    // A workspace that converts only signed and paid leads (Settings › Team). The server
    // refuses the conversion anyway; said here, before a dialog is filled in for nothing.
    if (currentOrg?.convertNeedsDeposit === true && !isReadyToConvert(parsePipeline(lead.pipelineState))) {
      toast.error(t('leadConversion.notReady'), {
        action: { label: t('leadConversion.openLead'), onClick: () => navigate(`/leads/${lead.id}`) },
      });
      return;
    }
    void ensureCompaniesAndContacts();
    setConvertDialogLead(lead);
    setConvertOptionsLoading(true);
    // An establishment's contact is its contact person, who can be one only with a name and
    // an email (the server refuses it otherwise); without them, it converts to its company and a deal.
    const place = leadKindOf(lead) === 'establishment';
    const personReachable = !place || (!!lead.contactPersonName?.trim() && !!lead.contactPersonEmail?.trim());
    setConvertForm({
      createContact: personReachable,
      createDeal: !personReachable,
      dealName: lead.name,
      dealValue: '',
      // Priced in the workspace's currency unless someone picks another, as a new deal is.
      dealCurrency: money.currency,
      dealStage: 'Qualification',
      pipelineId: undefined,
      dealStageId: undefined,
      createNewCompany: false,
      newCompanyName: companies.find((c) => c.id === lead.companyId)?.name ?? (place ? lead.name : ''),
      // The establishment's own company, which the server made or found for it.
      existingCompanyId: place ? lead.companyId ?? undefined : undefined,
      existingContactId: undefined,
      existingDealId: undefined,
    });
    // In the language set on the lead; one with none follows the workspace's, as the welcome does.
    setWelcome(draftFrom(onboardingSettings, lead.language));
    setWelcomeConfirm(false);
    Promise.all([getContacts(), getDeals(), getPipelines()])
      .then(([contacts, deals, pipelines]) => {
        const list = pipelines ?? [];
        setConvertOptions({ contacts: contacts ?? [], deals: deals ?? [], pipelines: list });
        // The pipeline and stage the dialog shows are the ones the deal goes into. They were
        // shown as if chosen but not sent, so the deal went on no pipeline at all.
        const first = list[0];
        if (first) {
          setConvertForm((f) => ({ ...f, pipelineId: f.pipelineId ?? first.id, dealStageId: f.dealStageId ?? openingStage(first)?.id }));
        }
      })
      .catch(() => {})
      .finally(() => setConvertOptionsLoading(false));
    // Read each time, so a portal connected in another tab is offered here straight away.
    getOnboardingSettings()
      .then((s) => {
        setOnboardingSettings(s);
        setWelcome(draftFrom(s, lead.language));
        // A workspace that welcomes every new customer converts into the deal the welcome
        // goes with: unticked, the usual conversion made a contact alone, no deal to find
        // and no welcome sent. The email is still previewed before anything goes.
        if (s?.configured && s.enabled && !place) setConvertForm((f) => (f.existingDealId ? f : { ...f, createDeal: true }));
      })
      .catch(() => setOnboardingSettings(null));
  };

  // An establishment converts into its company, its contact person and a deal.
  const convertPlace = leadKindOf(convertDialogLead) === 'establishment';
  const convertPersonName = convertPlace ? convertDialogLead?.contactPersonName?.trim() || '' : '';
  const convertPersonEmail = convertPlace ? convertDialogLead?.contactPersonEmail?.trim() || '' : convertDialogLead?.email ?? '';
  // Something to convert into. A person always becomes a contact (new or existing), as
  // before; an establishment may convert to a deal alone, as nobody there may be named yet.
  const convertChoiceMade = convertForm.createContact || !!convertForm.existingContactId
    || (convertPlace && (convertForm.createDeal || !!convertForm.existingDealId));
  const convertPipeline = convertForm.pipelineId
    ? convertOptions.pipelines.find((p) => p.id === convertForm.pipelineId)
    : convertOptions.pipelines[0];
  const convertStageList = (convertPipeline?.dealStages ?? []).slice().sort((a, b) => a.displayOrder - b.displayOrder);
  const defaultConvertStageId = (convertPipeline ? openingStage(convertPipeline)?.id : undefined) ?? convertStageList[0]?.id ?? 'Qualification';

  // A welcome goes with a deal (their membership) to the deal's contact: it goes when the
  // portal is connected, the person left it on, and both are there.
  const convertHasDeal = Boolean(convertForm.createDeal || convertForm.existingDealId);
  const welcomeExistingContact = convertForm.existingContactId
    ? convertOptions.contacts.find((c) => c.id === convertForm.existingContactId)
    : undefined;
  const welcomeNoEmail = convertPlace
    ? 'The establishment has no contact person with an email'
    : `${convertDialogLead?.name ?? 'This lead'} has no email address`;
  const welcomeBlocked = convertForm.existingContactId
    ? (welcomeExistingContact && !welcomeExistingContact.email?.trim() ? `${welcomeExistingContact.name} has no email address to send it to.` : null)
    : convertForm.createContact
      ? (convertPersonEmail ? null : `${welcomeNoEmail}: add one to the lead, or pick an existing contact above.`)
      : convertPersonEmail
        ? 'Needs a contact to send it to: choose "Create new contact" above.'
        : `${welcomeNoEmail}: pick an existing contact above to send it to.`;
  const welcomeGoes = Boolean(onboardingSettings?.configured && welcome.send && convertHasDeal && !welcomeBlocked);
  const welcomeDealName = convertForm.createDeal
    ? convertForm.dealName?.trim() || convertDialogLead?.name
    : convertOptions.deals.find((d) => d.id === convertForm.existingDealId)?.name;
  // Shown where a welcome can be sent or set up: a club, a connected portal, or a deal picked.
  const showWelcomeChoice = Boolean(onboardingSettings?.configured || modules.club || convertHasDeal);
  // Choosing the welcome adds the deal it goes with when none is picked.
  const turnWelcomeOn = () => {
    setWelcome((w) => ({ ...w, send: true }));
    if (!convertHasDeal) setConvertForm((f) => ({ ...f, createDeal: true }));
  };
  const welcomePreview = useMemo(
    () => (welcomeConfirm && convertDialogLead
      ? toPreviewRequest(welcome, {
        name: convertRecipient(convertDialogLead).name,
        email: convertRecipient(convertDialogLead).email,
        company: convertDialogLead.companyName ?? companies.find((c) => c.id === convertDialogLead.companyId)?.name,
        dealName: convertForm.createDeal ? convertForm.dealName || convertDialogLead.name : undefined,
      })
      : null),
    [welcomeConfirm, convertDialogLead, welcome, companies, convertForm.createDeal, convertForm.dealName],
  );

  const handleConvert = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!convertDialogLead) return;
    if (!convertChoiceMade) {
      toast.error(messages.validation.selectContactOrDeal);
      return;
    }
    // The amount as a number, read here: the server took plain digits only, so
    // "10'000" or "CHF 10,000" made the whole conversion fail with "Something went wrong".
    const { dealValue, ...form } = convertForm;
    // Only ids go to the server: an empty one made it refuse the whole conversion.
    const pipelineId = isRecordId(form.pipelineId) ? form.pipelineId : undefined;
    const dealStageId = isRecordId(form.dealStageId) ? form.dealStageId : undefined;
    const request = {
      ...form,
      pipelineId,
      dealStageId,
      dealStage: (dealStageId && convertStageList.find((st) => st.id === dealStageId)?.name) || form.dealStage,
    };
    const dealAmount = dealValue?.trim() ? parseMoneyInput(dealValue) : 0;
    if (convertForm.createDeal && dealAmount === null) {
      toast.error(AMOUNT_HINT);
      return;
    }
    // With a welcome, the person sees the email as it will go and confirms it first.
    if (welcomeGoes && !welcomeConfirm) {
      setWelcomeConfirm(true);
      return;
    }
    setConverting(true);
    try {
      const result = await convertLead(convertDialogLead.id, convertForm.createDeal
        ? { ...request, dealAmount: dealAmount ?? 0, dealCurrency: convertForm.dealCurrency || money.currency }
        : { ...request, dealCurrency: undefined });
      if (result) {
        const parts: string[] = [];
        // The result names the lead's company whether or not one was made.
        if (result.companyId && convertForm.createNewCompany) parts.push('company created');
        if (result.contactId) parts.push('contact created');
        if (result.dealId) parts.push('deal created');
        const newDealId = result.dealId;
        toast.success(
          parts.length ? `Lead converted: ${parts.join(', ')}` : messages.success.leadConverted,
          newDealId && !welcomeGoes ? { action: { label: 'Open the deal', onClick: () => navigate(`/deals/${newDealId}`) } } : undefined,
        );
        if (welcomeGoes && result.dealId) {
          setWelcomeProgress({ dealId: result.dealId, name: convertRecipient(convertDialogLead).name ?? convertDialogLead.name, request: toStartRequest(welcome, convertDialogLead.id) });
        }
        setWelcomeConfirm(false);
        setConvertDialogLead(null);
      } else {
        toast.error(messages.errors.generic);
      }
    } catch (err) {
      if (err instanceof ApiError && err.code === 'Lead.NotReadyToConvert') {
        // The rule was turned on, or the lead's phases changed, while the dialog was open.
        toast.error(t('leadConversion.notReady'));
        setWelcomeConfirm(false);
        setConvertDialogLead(null);
        return;
      }
      // The server says why ("A currency is a three-letter ISO code"); "Something went
      // wrong" left people guessing which field it was.
      toast.error(err instanceof Error && err.message ? err.message : messages.errors.generic);
      setWelcomeConfirm(false);
    } finally {
      setConverting(false);
    }
  };

  const openEdit = (lead: Lead) => {
    void ensureCompaniesAndContacts();
    setEditingLead(lead);
    setForm(leadEditForm(lead, sourceOptions, statusOptions));
    setDialogOpen(true);
  };

  // The dialog's save is checked against the version it opened with, and the row may be
  // hours old or behind this page's own inline assignment or referrer. So the dialog
  // starts from the lead as it is now (see useFreshLeadOnOpen): the fresh copy goes into
  // the form, with its version, while nothing has been typed. The row itself is left
  // to the save: a change to the list re-runs the ?edit hand-over below, which opens
  // the dialog again on the row while its param lingers, over what is being typed.
  const formOfLead = useCallback(
    (lead: Lead) => leadEditForm(lead, sourceOptions, statusOptions),
    [sourceOptions, statusOptions],
  );
  useFreshLeadOnOpen(
    dialogOpen ? editingLead?.id : undefined,
    editingLead ? formOfLead(editingLead) : null,
    setForm,
    formOfLead,
  );

  // Lead detail lives on its own page (/leads/:id). A click opens that page
  // in a new browser tab so the list (filters, sort, scroll) stays put.
  const openDetail = (lead: Lead) => {
    window.open(recordHref(`/leads/${lead.id}`, lead.name, 'Leads'), '_blank', 'noopener,noreferrer');
  };

  // Migrate any legacy `?leadId=` deep-links to the new page, then handle
  // hand-offs from the detail page: `?convertLeadId=<id>` opens the convert
  // dialog; `?edit=<id>` opens the edit wizard. Each cleans up its own param, and
  // each is handled once: the list arriving while the param still lingers used to
  // open the dialog a second time, on the list's older copy of the lead, over the
  // fresh one the hand-over had just read.
  const handedOver = useRef<string | null>(null);
  useEffect(() => {
    const legacyLeadId = searchParams.get('leadId');
    if (legacyLeadId) {
      navigate(`/leads/${legacyLeadId}`, { replace: true });
      return;
    }
    const convertLeadId = searchParams.get('convertLeadId');
    if (convertLeadId) {
      if (handedOver.current === `convert:${convertLeadId}`) return;
      handedOver.current = `convert:${convertLeadId}`;
      const target = leads.find((l) => l.id === convertLeadId);
      const consumeParam = () => {
        setSearchParams(
          (prev) => {
            const p = new URLSearchParams(prev);
            p.delete('convertLeadId');
            return p;
          },
          { replace: true },
        );
      };
      if (target) {
        openConvert(target);
        consumeParam();
      } else {
        getLeadById(convertLeadId)
          .then((lead) => {
            if (lead) openConvert(lead);
            consumeParam();
          })
          .catch(() => consumeParam());
      }
      return;
    }
    const editLeadId = searchParams.get('edit');
    if (editLeadId) {
      if (handedOver.current === `edit:${editLeadId}`) return;
      handedOver.current = `edit:${editLeadId}`;
      const target = leads.find((l) => l.id === editLeadId);
      const consumeParam = () => {
        setSearchParams(
          (prev) => {
            const p = new URLSearchParams(prev);
            p.delete('edit');
            return p;
          },
          { replace: true },
        );
      };
      if (target) {
        openEdit(target);
        consumeParam();
      } else {
        getLeadById(editLeadId)
          .then((lead) => {
            if (lead) openEdit(lead);
            consumeParam();
          })
          .catch(() => consumeParam());
      }
    }
    // openEdit is re-created each render but only sets state; the effect is
    // idempotent (one-shot per ?edit / ?convertLeadId param), so listing it as
    // a dep would only cause needless re-runs.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [leads, searchParams, navigate, setSearchParams]);

  // Keyboard shortcuts: `/` focuses search, `n` opens "New lead".
  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      const target = e.target as HTMLElement | null;
      const isTyping = !!target && (
        target.tagName === 'INPUT' ||
        target.tagName === 'TEXTAREA' ||
        target.isContentEditable
      );
      if (e.metaKey || e.ctrlKey || e.altKey) return;
      if (e.key === '/' && !isTyping) {
        e.preventDefault();
        searchInputRef.current?.focus();
        searchInputRef.current?.select();
      } else if (e.key.toLowerCase() === 'n' && !isTyping && !dialogOpen && !quickAddOpen) {
        e.preventDefault();
        setQuickAddOpen(true);
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [dialogOpen, quickAddOpen]);

  // Selection helpers
  const toggleSelected = (leadId: string) => {
    setSelectedIds((prev) => {
      const next = new Set(prev);
      if (next.has(leadId)) next.delete(leadId);
      else next.add(leadId);
      return next;
    });
  };
  const clearSelection = () => setSelectedIds(new Set());

  // Inline status change from the card — saves a round-trip through the detail modal.

  // Inline quick-log activity from the card.
  const handleQuickLogActivity = async (
    lead: Lead,
    payload: QuickLogPayload,
  ) => {
    await createActivity({ ...payload, leadId: lead.id });
    try {
      const list = await getActivitiesByLead(lead.id);
      setPageActivities((prev) => {
        const next = new Map(prev);
        next.set(
          lead.id,
          [...list].sort((x, y) => Date.parse(activityTime(y)) - Date.parse(activityTime(x))),
        );
        return next;
      });
    } catch {
      /* refresh failure is non-fatal */
    }
  };

  // Reassign a lead's owner inline from its card. Persisted server-side so the
  // whole org sees the same owner; the local store is kept as a demo-mode /
  // offline fallback and mirrors the optimistic update.
  const handleAssignLead = (lead: Lead, userId: string) => {
    const next = userId || undefined;
    setLeads((prev) => prev.map((l) => (l.id === lead.id ? { ...l, assignedToId: next } : l)));
    setLeadAssignments((prev) => {
      const updated = { ...prev };
      if (next) updated[lead.id] = next;
      else delete updated[lead.id];
      saveLeadAssignments(updated);
      return updated;
    });
    const member = userId ? orgMembersById.get(userId) : null;
    // Persist to the backend. On failure the optimistic state above still shows
    // the change locally; surface an error so the user knows it wasn't saved.
    assignLead(lead.id, next ?? null)
      .then((updated) => {
        if (!updated) toast.error('Failed to save assignment');
      })
      .catch(() => toast.error('Failed to save assignment'));
    createActivity({ type: 'system', subject: member ? `Assigned to ${member.name}` : 'Unassigned', leadId: lead.id }).catch(() => {});
    toast.success(member ? `Assigned to ${member.name}` : 'Lead unassigned');
  };

  // Bulk operations

  const runBulkDelete = async () => {
    if (selectedIds.size === 0 || bulkBusy) return;
    if (!window.confirm(`Delete ${selectedIds.size} lead${selectedIds.size === 1 ? '' : 's'}? This cannot be undone.`)) {
      return;
    }
    setBulkBusy(true);
    const ids = Array.from(selectedIds);
    try {
      const results = await Promise.allSettled(ids.map((id) => deleteLead(id)));
      const successIds = new Set<string>();
      let failed = 0;
      results.forEach((r, idx) => {
        if (r.status === 'fulfilled' && r.value) {
          successIds.add(ids[idx]!);
        } else {
          failed++;
        }
      });
      if (failed === 0) {
        toast.success(`Deleted ${ids.length} lead${ids.length === 1 ? '' : 's'}`);
      } else {
        toast.error(`${failed} of ${ids.length} deletes failed`);
      }
      clearSelection();
    } finally {
      setBulkBusy(false);
    }
  };

  const runBulkApply = async (patch: { source?: string; assignedToUserId?: string }) => {
    if (!patch.source && !patch.assignedToUserId) return;
    try {
      const result = await bulkUpdateLeads({ ids: Array.from(selectedIds), ...patch });
      // Converted leads are skipped by the server; say so rather than letting the
      // count quietly fall short of the selection.
      const skipped = result.missing > 0 ? ` ${result.missing} skipped (converted, or no longer available).` : '';
      if (result.updated > 0) toast.success(`Updated ${result.updated} lead${result.updated === 1 ? '' : 's'}.${skipped}`);
      else toast.warning(`Nothing was updated.${skipped}`);
      clearSelection();
    } catch (err) {
      // There was no catch at all: a failure was an unhandled rejection and the
      // user saw nothing happen.
      toast.error(err instanceof Error && err.message ? err.message : 'Those leads could not be updated.');
    }
  };

  const handleLeadUpdate = (updatedLead: Lead) => {
    const existingLead = leads.find((l) => l.id === updatedLead.id);
    const mergedLead: Lead = {
      ...(existingLead ?? updatedLead),
      ...updatedLead,
      createdAtUtc: updatedLead.createdAtUtc ?? existingLead?.createdAtUtc ?? leadCreatedAtMap[updatedLead.id] ?? new Date().toISOString(),
      assignedToId: updatedLead.assignedToId ?? existingLead?.assignedToId,
      // The server's answer, including a referrer that was just cleared.
      referredByContactId: updatedLead.referredByContactId,
      referredByContactName: updatedLead.referredByContactName,
      // Only list reads carry relationships; an edit's answer leaves them as they were.
      relationships: updatedLead.relationships ?? existingLead?.relationships,
    };

    const updatedAssignments = { ...leadAssignments };
    if (mergedLead.assignedToId) {
      updatedAssignments[mergedLead.id] = mergedLead.assignedToId;
    } else {
      delete updatedAssignments[mergedLead.id];
    }
    setLeadAssignments(updatedAssignments);
    saveLeadAssignments(updatedAssignments);
    const updatedCreatedAtMap = {
      ...leadCreatedAtMap,
      [mergedLead.id]: mergedLead.createdAtUtc ?? new Date().toISOString(),
    };
    setLeadCreatedAtMap(updatedCreatedAtMap);
    saveLeadCreatedAtMap(updatedCreatedAtMap);
    setLeads((prev) => {
      const hasLead = prev.some((l) => l.id === mergedLead.id);
      if (!hasLead) return [mergedLead, ...prev];
      return prev.map((l) => (l.id === mergedLead.id ? mergedLead : l));
    });
  };

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    const problem = leadFormProblem(form);
    if (problem) {
      toast.error(form.kind === 'establishment' ? problem : messages.validation.nameAndEmailRequired);
      return;
    }
    setSaving(true);
    try {
      // Only send leadSourceId/leadStatusId if they are valid GUIDs (not fallback string values)
      const validLeadSourceId = isValidGuid(form.leadSourceId) ? form.leadSourceId : undefined;
      const validLeadStatusId = isValidGuid(form.leadStatusId) ? form.leadStatusId : undefined;
      const leadScore = form.leadScore ? parseInt(form.leadScore, 10) : undefined;
      const validLeadScore = leadScore !== undefined && !isNaN(leadScore) && leadScore >= 0 && leadScore <= 100 ? leadScore : undefined;

      if (editingLead) {
        const updated = await updateLead(editingLead.id, {
          // The kind and its own fields: a person's job title, an establishment's address and contact person.
          ...leadProfilePayload(form, 'update', leadKindOf(editingLead)),
          name: form.name.trim(),
          email: form.email.trim(),
          // An emptied field is sent as null, which takes it off; left out, it was kept.
          phone: form.phone.trim() || null,
          companyId: form.companyId || null,
          source: form.source || undefined,
          status: form.status,
          leadSourceId: validLeadSourceId,
          leadStatusId: validLeadStatusId,
          leadScore: validLeadScore,
          description: form.description.trim() || null,
          lifecycleStage: form.lifecycleStage || null,
          // The dialog sends back every field it shows, so the save is refused, rather
          // than written over, when someone saved the lead after the copy its fields came
          // from was read (the list's, or the fresher one the dialog read as it opened).
          version: form.version || undefined,
        });
        if (updated) {
          // The referrer has its own endpoint, saved for the whole team; sent when it was
          // changed from that copy's.
          const referredByContactId = form.referredByContactId || null;
          const saved = referredByContactId !== (form.referredByContactIdAsRead || null)
            ? await setLeadReferral(editingLead.id, referredByContactId) ?? updated
            : updated;
          handleLeadUpdate({ ...updated, referredByContactId: saved.referredByContactId, referredByContactName: saved.referredByContactName });
          toast.success(messages.success.leadUpdated);
          setDialogOpen(false);
        } else {
          toast.error(messages.errors.generic);
        }
      } else {
        const onCreated = async () => {
          toast.success(messages.success.leadCreated);
          setDialogOpen(false);
        };
        const created = await createLeadOrOfferDuplicate({
          ...leadProfilePayload(form, 'create'),
          name: form.name.trim(),
          email: form.email.trim(),
          phone: form.phone.trim() || undefined,
          // An establishment's company is made or found by the server from its name.
          companyId: form.kind === 'establishment' ? undefined : form.companyId || undefined,
          source: form.source || undefined,
          status: form.status,
          leadSourceId: validLeadSourceId,
          leadStatusId: validLeadStatusId,
          leadScore: validLeadScore,
          description: form.description.trim() || undefined,
          lifecycleStage: form.lifecycleStage || undefined,
          // Chosen in the dialog's "Referred By" field. It was dropped on create before.
          referredByContactId: form.referredByContactId || undefined,
        }, onCreated);
        if (created === 'offered') return;
        if (created) await onCreated();
        else toast.error(messages.errors.generic);
      }
    } catch (err) {
      if (isEditConflict(err) && editingLead) {
        // The latest copy in the list and in the dialog, for the change to be made again.
        const leadId = editingLead.id;
        showEditConflict(err.message, () => {
          void getLeadById(leadId)
            .then((fresh) => {
              if (!fresh) return;
              handleLeadUpdate(fresh);
              openEdit(fresh);
            })
            .catch(() => toast.error(messages.errors.generic));
        });
      } else {
        // The server's reason when it gave one (e.g. "An open lead with this email already exists").
        toast.error(err instanceof ApiError && err.message ? err.message : messages.errors.generic);
      }
    } finally {
      setSaving(false);
    }
  };

  const companyName = (lead: Lead) =>
    lead.companyName ?? (lead.companyId ? companies.find((c) => c.id === lead.companyId)?.name : undefined) ?? '—';
  /** The company a card names, or null when there is none to name. */
  const cardCompany = (lead: Lead) => {
    const name = companyName(lead);
    return name === '—' ? null : name;
  };

  const stats = leadStats ?? {
    total: totalCount,
    converted: 0,
    active: totalCount,
    newLeads: 0,
    contacted: 0,
    qualified: 0,
    conversionRate: 0,
    thisWeek: 0,
    hotLeads: 0,
  };

  // An empty list that something narrows is "nothing matches", not a workspace without
  // leads. The list opens on Active, which hides converted leads: someone who searched
  // for a customer they had just converted was shown "Add your first lead".
  const listNarrowed = debouncedSearch.trim() !== ''
    || activeFilterCount > (filterConverted === 'active' ? 1 : 0)
    || (filterConverted === 'active' && stats.converted > 0);

  const conversionRate = Math.max(0, Math.min(100, stats.conversionRate));
  /** A figure's share of every lead, for the bar along its tile. */
  const shareOf = (n: number) => (stats.total > 0 ? n / stats.total : 0);
  const activeOn = filterConverted === 'active';
  const convertedOn = filterConverted === 'converted';
  const qualifiedOn = qualifiedFilterNames.length > 0
    && filterStatuses.length === qualifiedFilterNames.length
    && qualifiedFilterNames.every((name) => filterStatuses.includes(name));
  const convertedHint = stats.converted === 0
    ? 'none became deals'
    : `${stats.converted.toLocaleString(currentNumberLocale())} became ${stats.converted === 1 ? 'a deal' : 'deals'}`;
  // The page's numbers, in its header. Active, Converted and Qualified switch
  // their filter on and off, and say which is on.
  // How this person likes leads shown: the gallery, a list or a table, saved for them.
  const view = useViewPreference('leads', { layouts: ['grid', 'list', 'table'] });
  const flexColumns = useFlexColumns('lead', filteredLeads, leadIdOf, view);
  const leadDate = (iso?: string) => {
    if (!iso) return '—';
    const d = new Date(iso);
    return Number.isNaN(d.getTime()) ? '—' : d.toLocaleDateString(currentDateLocale(), { month: 'short', day: 'numeric', year: 'numeric' });
  };
  const statusPill = (status: string) => {
    const c = STATUS_BADGE_COLORS[status] ?? { bg: 'bg-slate-100', text: 'text-slate-600', border: 'border-slate-200', dot: 'bg-slate-400' };
    return (
      <span className={`inline-flex items-center gap-1.5 rounded-full border px-2 py-0.5 text-xs font-medium ${c.bg} ${c.text} ${c.border}`}>
        <span className={`h-1.5 w-1.5 rounded-full ${c.dot}`} aria-hidden />
        {status}
      </span>
    );
  };
  /** A lead's tick for bulk changes, in the list and table as on its card. */
  const leadPick = (lead: Lead) => (isReadOnly ? null : (
    <span onClick={(e) => e.stopPropagation()} className="flex items-center">
      <Checkbox
        checked={selectedIds.has(lead.id)}
        onCheckedChange={() => toggleSelected(lead.id)}
        aria-label={`Select ${lead.name}`}
      />
    </span>
  ));
  const leadColumns: RecordColumn<Lead>[] = [
    {
      id: 'name',
      label: 'Lead',
      required: true,
      cell: (l) => (
        <span className="flex items-center gap-2.5">
          {leadPick(l)}
          <LeadAvatar lead={l} size="sm" />
          <span className="truncate">{l.name}</span>
        </span>
      ),
    },
    // Only where leads can be establishments: a people-only workspace's table is as it was.
    ...(leadKinds.establishments
      ? [{
        id: 'kind',
        label: 'Kind',
        // Every lead is an establishment where the workspace has no people.
        byDefault: leadKinds.choose,
        cell: (l: Lead) => (leadKindOf(l) === 'establishment' ? establishmentTypeLabel(l.establishmentType) : 'Person'),
      } satisfies RecordColumn<Lead>]
      : []),
    { id: 'status', label: 'Status', cell: (l) => statusPill(l.status) },
    ...(leadKinds.establishments
      ? [
        { id: 'city', label: 'City', cell: (l: Lead) => l.city || '—' } satisfies RecordColumn<Lead>,
        {
          id: 'contactPerson',
          label: 'Contact person',
          cell: (l: Lead) => (leadKindOf(l) === 'establishment' ? l.contactPersonName || '—' : '—'),
        } satisfies RecordColumn<Lead>,
      ]
      : []),
    { id: 'company', label: 'Company', byDefault: !leadKinds.establishments, cell: (l) => companyName(l) },
    { id: 'email', label: 'Email', cell: (l) => l.email || '—' },
    { id: 'phone', label: 'Phone', byDefault: false, cell: (l) => l.phone || '—' },
    { id: 'owner', label: 'Owner', cell: (l) => (l.assignedToId ? orgMembersById.get(l.assignedToId)?.name ?? l.assignedToName ?? '—' : 'Unassigned') },
    { id: 'source', label: 'Source', byDefault: false, cell: (l) => l.source || '—' },
    { id: 'score', label: 'Score', numeric: true, byDefault: false, cell: (l) => (l.leadScore == null ? '—' : l.leadScore) },
    { id: 'country', label: 'Country', byDefault: false, cell: (l) => l.country || '—' },
    { id: 'lastContacted', label: 'Last contacted', cell: (l) => leadDate(l.lastContactedAt) },
    { id: 'created', label: 'Added', byDefault: false, cell: (l) => leadDate(l.createdAtUtc) },
  ];
  const allLeadColumns = [...leadColumns, ...flexColumns];

  /**
   * Open the list as a saved view has it: its address is put in place first, and once it is,
   * the page's own filters (kept in its state as well as its address) are read from it. They
   * used to be set at the same moment as the address: the effects that mirror them into the
   * address then ran against the address before the view and wrote it back over the view, so
   * its tag and field conditions and its search were lost. The search follows the address on
   * its own (the effect that keeps the box in step with it).
   */
  const openingViewRef = useRef(false);
  const applyLeadView = (next: URLSearchParams) => {
    openingViewRef.current = true;
    setSearchParams(next);
  };
  useEffect(() => {
    if (!openingViewRef.current) return;
    openingViewRef.current = false;
    const statuses = searchParams.get('statuses');
    setFilterStatuses(statuses ? statuses.split(',').map((x) => x.trim()).filter(Boolean) : []);
    setFilterSource(searchParams.get('source') ?? 'all');
    const converted = searchParams.get('converted');
    setFilterConverted(converted === 'all' || converted === 'converted' ? converted : 'active');
    setFilterAssignment(searchParams.get('assignment') || 'all');
    const kind = searchParams.get('kind');
    setFilterKind(kind === 'person' || kind === 'establishment' ? kind : 'all');
    const sort = searchParams.get('sort');
    setSortField(sort === 'name' || sort === 'email' || sort === 'status' ? sort : 'createdAt');
    setSortDirection(searchParams.get('dir') === 'asc' ? 'asc' : 'desc');
    setSalesFilters(Object.fromEntries((Object.keys(EMPTY_SALES_TRACKER_FILTERS) as (keyof SalesTrackerFilterState)[])
      .map((key) => [key, searchParams.get(`st.${key}`) ?? EMPTY_SALES_TRACKER_FILTERS[key]])) as unknown as SalesTrackerFilterState);
  }, [searchParams]);

  const leadHeroStats: PageStat[] = [
    { label: 'Total leads', value: stats.total, icon: Users, tone: 'orange', hint: `${stats.active.toLocaleString(currentNumberLocale())} active`, progress: shareOf(stats.active) },
    {
      label: 'Active', value: stats.active, icon: Target, tone: 'sky', hint: 'still open', pressed: activeOn, progress: shareOf(stats.active),
      onClick: () => {
        setFilterConverted((current) => (current === 'active' ? 'all' : 'active'));
        setShowFilters(true);
      },
      actionLabel: activeOn
        ? `Active, ${stats.active}. Filter is on. Activate to show every lead.`
        : `Active, ${stats.active}. Still open. Activate to filter the list.`,
    },
    { label: 'Hot', value: stats.hotLeads, icon: Zap, tone: 'rose', hint: 'score 70+', progress: shareOf(stats.hotLeads) },
    {
      label: 'Converted', value: conversionRate, icon: CheckCircle2, tone: 'teal', hint: convertedHint, pressed: convertedOn, progress: conversionRate / 100,
      format: (n) => `${n === conversionRate ? conversionRate.toLocaleString(currentNumberLocale()) : Math.round(n)}%`,
      onClick: () => {
        setFilterConverted((current) => (current === 'converted' ? 'all' : 'converted'));
        setShowFilters(true);
      },
      actionLabel: convertedOn
        ? `Converted, ${conversionRate} percent. Filter is on. Activate to show every lead.`
        : `Converted, ${conversionRate} percent. ${convertedHint}. Activate to filter the list.`,
    },
    { label: 'This week', value: stats.thisWeek, icon: Sparkles, tone: 'violet', hint: 'added in 7 days', progress: shareOf(stats.thisWeek) },
    {
      label: 'Qualified', value: stats.qualified, icon: Handshake, tone: 'emerald', hint: 'or further', pressed: qualifiedOn, progress: shareOf(stats.qualified),
      onClick: qualifiedFilterNames.length > 0
        ? () => {
          setFilterStatuses((current) => {
            const on = current.length === qualifiedFilterNames.length
              && qualifiedFilterNames.every((name) => current.includes(name));
            return on ? [] : qualifiedFilterNames;
          });
          setShowFilters(true);
        }
        : undefined,
      actionLabel: qualifiedOn
        ? `Qualified, ${stats.qualified}. Filter is on. Activate to clear it.`
        : `Qualified, ${stats.qualified}. Qualified or further. Activate to filter the list.`,
    },
  ];

  return (
    <div className="min-h-screen flex flex-col bg-gradient-subtle">
      <AppHeader />
      <LeadAssignmentMigrationDialog onMigrated={fetchLeads} />
      <LeadReferralMigrationDialog onMigrated={fetchLeads} />
      <StatusReconcileDialog
        open={reconcileOpen}
        onOpenChange={setReconcileOpen}
        statusOptions={statusOptions.map((o) => ({ id: o.id, name: o.name, displayOrder: o.displayOrder }))}
        statusesLoaded={statusesLoaded}
        onApplied={(updated) => {
          // Reflect the new statuses in the loaded page without a refetch, so the
          // banner disappears for exactly the leads that were actually fixed.
          setLeads((prev) => prev.map((l) => updated.find((u) => u.id === l.id) ?? l));
        }}
      />
      <PageEnter ready={!listLoading}>
        <main id={MAIN_CONTENT_ID} className="flex-1 w-full px-[var(--page-padding)] py-[var(--main-block-padding-y)]" tabIndex={-1}>
          {/* Discovery for a problem nobody would otherwise go looking for: a lead
              can carry advanced steps while its status still reads New, and until
              auto-sync existed that was the normal state of the book. */}
          {!isReadOnly && pageStatusFixes.length > 0 && (
            <div className="mb-5 flex flex-col gap-3 rounded-2xl border border-amber-200 bg-amber-50/80 p-4 sm:flex-row sm:items-center sm:justify-between">
              <div className="flex items-start gap-2.5">
                <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0 text-amber-600" />
                <div>
                  <p className="text-sm font-bold text-amber-900">
                    {pageStatusFixes.length} lead{pageStatusFixes.length === 1 ? '' : 's'} here
                    {pageStatusFixes.length === 1 ? ' has' : ' have'} a status that does not match
                    {pageStatusFixes.length === 1 ? ' its' : ' their'} steps
                  </p>
                  <p className="mt-0.5 text-xs text-amber-800/80">
                    Steps were recorded without the status following. Reviewing checks every lead,
                    not just this page.
                  </p>
                </div>
              </div>
              <Button
                onClick={() => setReconcileOpen(true)}
                className="shrink-0 gap-1.5 bg-amber-600 hover:bg-amber-700"
              >
                <RefreshCw className="h-4 w-4" /> Review and fix
              </Button>
            </div>
          )}
          <PageHero
            icon={Users}
            tone="orange"
            title="Leads"
            subtitle={listLoading ? 'Loading…' : refreshing ? 'Updating…' : 'Manage and qualify your sales leads'}
            badges={!listLoading && totalCount > 0 && (
              <>
                {stats.hotLeads > 0 && (
                  <span className="inline-flex items-center gap-1 rounded-full bg-gradient-to-r from-orange-500 to-rose-500 px-2 py-0.5 text-[11px] font-bold text-white shadow-sm">
                    <Zap className="h-3 w-3" aria-hidden />
                    {stats.hotLeads} hot, ready for outreach
                  </span>
                )}
                {stats.newLeads > 3 && (
                  <span className="inline-flex items-center gap-1 rounded-full bg-sky-100 px-2 py-0.5 text-[11px] font-semibold text-sky-700">
                    <Clock className="h-3 w-3" aria-hidden />
                    {stats.newLeads} awaiting first contact
                  </span>
                )}
              </>
            )}
            actions={
              <>
                {!isReadOnly && (
                  <>
                    <Button onClick={() => navigate('/leads/routing')} variant="outline" className={heroSecondary} aria-label="Routing">
                      <SlidersHorizontal className="h-4 w-4" />
                      <span className="hidden sm:inline">Routing</span>
                    </Button>
                    <Button onClick={() => navigate('/leads/webhook')} variant="outline" className={heroSecondary} aria-label="Webhook">
                      <Link2 className="h-4 w-4" />
                      <span className="hidden sm:inline">Webhook</span>
                    </Button>
                    <Button onClick={() => navigate('/leads/import')} variant="outline" className={heroSecondary} aria-label="Import">
                      <Upload className="h-4 w-4" />
                      <span className="hidden sm:inline">Import</span>
                    </Button>
                  </>
                )}
                {/* A newsletter inviting the leads chosen to book a meeting: for whoever may send it (records.edit). */}
                <LeadNewsletterButton
                  className={heroSecondary}
                  statuses={newsletterStatuses}
                  sources={newsletterSources}
                  members={orgMembers}
                />
                {/* Export is read-only, so viewers keep it, where their role lets them export. */}
                {canExport && (
                  <Button onClick={handleExportLeads} disabled={exporting} variant="outline" className={`${heroSecondary} disabled:opacity-60`} aria-label={exporting ? 'Exporting...' : 'Export CSV'}>
                    <Download className={`h-4 w-4 ${exporting ? 'animate-pulse' : ''}`} />
                    <span className="hidden sm:inline">{exporting ? 'Exporting...' : 'Export CSV'}</span>
                  </Button>
                )}
                {!isReadOnly && (
                  <Button onClick={openCreate} className={heroPrimary('orange')}>
                    <Plus className="h-4 w-4" />
                    Add Lead
                  </Button>
                )}
              </>
            }
            stats={!listLoading && totalCount > 0 ? leadHeroStats : undefined}
          />

        <DuplicateMerge spec={LEAD_DUPLICATES} onMerged={() => { void fetchLeads(); }} />

        {/* Sales Tracker dashboard — collapsible KPI + charts panel that
            mirrors the P46 Excel workbook. Sits above the filter bar so
            it's the first thing a user sees when opening Leads. */}
        <SalesTrackerPanel leads={leads} />

        {/* Search, filter and sort */}
        <div className="relative mb-6 overflow-hidden rounded-2xl border border-slate-200/80 bg-white/85 p-4 shadow-sm backdrop-blur">
          {/* Decorative elements */}
          <div className="absolute top-0 right-0 w-32 h-32 bg-orange-300/25 rounded-full blur-2xl -mr-10 -mt-10" />
          <div className="absolute bottom-0 left-0 w-24 h-24 bg-violet-300/25 rounded-full blur-2xl -ml-10 -mb-10" />
          
          <div className="relative flex flex-col sm:flex-row gap-3">
            {/* Search Input - Enhanced */}
            <div className="relative flex-1 group">
              <div className="absolute inset-0 bg-gradient-to-r from-orange-500/20 via-amber-500/20 to-orange-500/20 rounded-xl blur-xl opacity-0 group-hover:opacity-50 group-focus-within:opacity-100 transition-all duration-500" />
              <div className="relative">
                <div className="absolute left-3 top-1/2 -translate-y-1/2 w-8 h-8 rounded-lg bg-gradient-to-br from-orange-100 to-pink-100 flex items-center justify-center group-focus-within:from-orange-200 group-focus-within:to-pink-200 transition-all duration-300">
                  <Search className="w-4 h-4 text-orange-500 group-focus-within:text-orange-600 transition-colors" aria-hidden />
                </div>
                <Input
                  ref={searchInputRef}
                  type="search"
                  placeholder={leadKinds.establishments ? 'Search by name, city, contact person, email or phone…  (press / )' : 'Search by name, email, or phone…  (press / )'}
                  value={searchQuery}
                  onChange={(e) => setSearchQuery(e.target.value)}
                  className="pl-14 pr-10 h-11 rounded-xl border border-slate-200 bg-slate-50/80 text-slate-900 placeholder:text-slate-400 focus:border-orange-300 focus:ring-4 focus:ring-orange-200/50 focus:bg-white hover:bg-white hover:border-slate-300 transition-all duration-300"
                  aria-label="Search leads"
                />
                {searchQuery && (
                  <button
                    type="button"
                    onClick={() => setSearchQuery('')}
                    className="absolute right-3 top-1/2 -translate-y-1/2 w-6 h-6 rounded-md bg-slate-100 hover:bg-red-50 flex items-center justify-center text-slate-500 hover:text-red-500 transition-all duration-200"
                  >
                    <X className="w-3.5 h-3.5" />
                  </button>
                )}
              </div>
            </div>

            {/* Filter & Sort Controls */}
            <div className="flex flex-wrap items-center gap-2">
              {/* Filter Button - Enhanced */}
              <div className="relative group/btn">
                <div className={`absolute inset-0 rounded-xl blur-lg transition-all duration-300 ${
                  showFilters || activeFilterCount > 0 
                    ? 'bg-gradient-to-r from-orange-500/40 to-amber-500/40 opacity-100' 
                    : 'bg-orange-200/50 opacity-0 group-hover/btn:opacity-60'
                }`} />
                <Button
                  variant="outline"
                  onClick={() => setShowFilters(!showFilters)}
                  className={`relative h-11 px-4 rounded-xl border shadow-sm transition-all duration-300 ${
                    showFilters || activeFilterCount > 0
                      ? 'bg-gradient-to-r from-orange-500 to-amber-500 border-orange-400/50 text-white hover:from-orange-400 hover:to-amber-400 hover:shadow-orange-500/25'
                      : 'bg-white border-slate-200 text-slate-700 hover:bg-orange-50 hover:border-orange-300 hover:text-orange-700'
                  }`}
                >
                  <div className={`w-6 h-6 rounded-lg flex items-center justify-center mr-2 transition-all duration-300 ${
                    showFilters || activeFilterCount > 0 ? 'bg-white/20' : 'bg-orange-100 text-orange-700'
                  }`}>
                    <SlidersHorizontal className="w-3.5 h-3.5" />
                  </div>
                  <span className="font-medium text-sm">Filters</span>
                  {activeFilterCount > 0 && (
                    <span className="ml-2 flex items-center justify-center w-5 h-5 rounded-md bg-white/25 text-white text-xs font-bold">
                      {activeFilterCount}
                    </span>
                  )}
                </Button>
              </div>

              {/* Sort Dropdown - Enhanced */}
              <div className="relative group/sort">
                <div className="absolute inset-0 bg-violet-200/50 rounded-xl blur-lg opacity-0 group-hover/sort:opacity-60 transition-all duration-300" />
                <Select
                  value={`${sortField}-${sortDirection}`}
                  onValueChange={(v) => {
                    const [field, dir] = v.split('-') as [typeof sortField, typeof sortDirection];
                    setSortField(field);
                    setSortDirection(dir);
                  }}
                >
                  <SelectTrigger aria-label="Sort leads by" className="relative h-11 w-[190px] rounded-xl border border-slate-200 bg-white text-slate-700 shadow-sm hover:bg-violet-50 hover:border-violet-300 focus:border-violet-300 focus:ring-2 focus:ring-violet-200/60 transition-all duration-300">
                    <div className="flex min-w-0 items-center gap-2">
                      <div className="w-6 h-6 shrink-0 rounded-lg bg-violet-100 flex items-center justify-center">
                        <ArrowUpDown className="w-3.5 h-3.5 text-violet-600" />
                      </div>
                      <span className="min-w-0 truncate text-sm">
                        {SORT_LABELS[`${sortField}-${sortDirection}`] ?? 'Sort by…'}
                      </span>
                    </div>
                  </SelectTrigger>
                <SelectContent>
                  <SelectItem value="createdAt-desc">
                    <span className="flex items-center gap-2">
                      <ArrowDown className="w-3.5 h-3.5 text-slate-500" />
                      Date added · newest first
                    </span>
                  </SelectItem>
                  <SelectItem value="createdAt-asc">
                    <span className="flex items-center gap-2">
                      <ArrowUp className="w-3.5 h-3.5 text-slate-500" />
                      Date added · oldest first
                    </span>
                  </SelectItem>
                  <SelectItem value="name-asc">
                    <span className="flex items-center gap-2">
                      <ArrowUp className="w-3.5 h-3.5 text-slate-500" />
                      Name A-Z
                    </span>
                  </SelectItem>
                  <SelectItem value="name-desc">
                    <span className="flex items-center gap-2">
                      <ArrowDown className="w-3.5 h-3.5 text-slate-500" />
                      Name Z-A
                    </span>
                  </SelectItem>
                  <SelectItem value="status-asc">
                    <span className="flex items-center gap-2">
                      <ArrowUp className="w-3.5 h-3.5 text-slate-500" />
                      Status A-Z
                    </span>
                  </SelectItem>
                  <SelectItem value="status-desc">
                    <span className="flex items-center gap-2">
                      <ArrowDown className="w-3.5 h-3.5 text-slate-500" />
                      Status Z-A
                    </span>
                  </SelectItem>
                  <SelectItem value="email-asc">
                    <span className="flex items-center gap-2">
                      <ArrowUp className="w-3.5 h-3.5 text-slate-500" />
                      Email A-Z
                    </span>
                  </SelectItem>
                  <SelectItem value="email-desc">
                    <span className="flex items-center gap-2">
                      <ArrowDown className="w-3.5 h-3.5 text-slate-500" />
                      Email Z-A
                    </span>
                  </SelectItem>
                </SelectContent>
              </Select>
              </div>

              <SavedViewsMenu list="leads" params={searchParams} onChange={applyLeadView} view={view} columns={columnChoices(allLeadColumns)} />
              <ViewSwitcher view={view} columns={columnChoices(allLeadColumns)} />
            </div>
          </div>

          {/* Tags and custom fields: filters and an order by a field, run by the server over every lead. */}
          <div className="mt-3 space-y-1">
            <FlexFilterBar
              entity="lead"
              params={searchParams}
              onChange={(next) => setSearchParams(next)}
              sortField={fieldSort?.key ?? null}
              sortDir={fieldSort?.dir}
              onSortField={(key, dir) => {
                const params = new URLSearchParams(searchParams);
                if (key) params.set('cfSort', `${key}:${dir}`);
                else params.delete('cfSort');
                params.set('page', '1');
                setSearchParams(params);
              }}
            />
            {useClientMode && (hasFlexFilters(flex) || fieldSort) && (
              <p className="text-xs text-amber-800" role="status">
                Tag and field filters, and an order by a field, apply when no owner, tracker filter or more than one status is chosen.
              </p>
            )}
          </div>

          {/* Expandable Filter Panel */}
          {showFilters && (
            <div className="mt-4 rounded-2xl border border-orange-100 bg-gradient-to-b from-orange-50/70 via-white to-white p-4 sm:p-5 shadow-sm animate-in slide-in-from-top-2 duration-200">
              {/* Panel header */}
              <div className="flex items-center justify-between gap-3 mb-4">
                <div className="flex items-center gap-2.5">
                  <div className="w-8 h-8 rounded-xl bg-gradient-to-br from-orange-400 to-pink-500 shadow-sm shadow-pink-500/20 flex items-center justify-center shrink-0">
                    <SlidersHorizontal className="w-4 h-4 text-white" />
                  </div>
                  <div>
                    <h3 className="text-sm font-semibold text-slate-900 leading-none">Refine results</h3>
                    <p className="text-[11px] text-slate-500 mt-1.5 leading-none">
                      {activeFilterCount > 0
                        ? `${activeFilterCount} filter${activeFilterCount === 1 ? '' : 's'} active`
                        : 'No filters applied'}
                    </p>
                  </div>
                </div>
                {activeFilterCount > 0 && (
                  <Button
                    variant="ghost"
                    size="sm"
                    onClick={clearFilters}
                    className="h-8 px-3 rounded-lg text-slate-500 hover:text-red-600 hover:bg-red-50 shrink-0"
                  >
                    <X className="w-3.5 h-3.5 mr-1" />
                    Clear all
                  </Button>
                )}
              </div>

              {/* Filter grid — 1 col on mobile, 2 on tablet, 4 on desktop */}
              <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-3 sm:gap-4">
                {/* Status Filter (multi-select) */}
                <div className="min-w-0">
                  <label className="flex items-center gap-2 text-[11px] font-semibold text-slate-500 uppercase tracking-wider mb-1.5">
                    <Tag className="w-3.5 h-3.5 text-orange-500" />
                    Status
                  </label>
                  <StatusFilterMultiSelect
                    options={statusOptions.map((s) => s.name)}
                    selected={filterStatuses}
                    onChange={setFilterStatuses}
                  />
                </div>

                {/* Source Filter */}
                <div className="min-w-0">
                  <label className="flex items-center gap-2 text-[11px] font-semibold text-slate-500 uppercase tracking-wider mb-1.5">
                    <Sparkles className="w-3.5 h-3.5 text-orange-500" />
                    Source
                  </label>
                  <Select value={filterSource} onValueChange={setFilterSource}>
                    <SelectTrigger aria-label="Source" className="w-full h-10 rounded-lg border-slate-200 bg-white text-slate-800 shadow-sm hover:border-orange-300 transition-colors">
                      <SelectValue placeholder="All sources" />
                    </SelectTrigger>
                    <SelectContent>
                      <SelectItem value="all">All sources</SelectItem>
                      {sourceOptions.map((s) => (
                        <SelectItem key={s.id} value={s.name}>
                          {s.name}
                        </SelectItem>
                      ))}
                    </SelectContent>
                  </Select>
                </div>

                {/* Converted Filter */}
                <div className="min-w-0">
                  <label className="flex items-center gap-2 text-[11px] font-semibold text-slate-500 uppercase tracking-wider mb-1.5">
                    <RefreshCw className="w-3.5 h-3.5 text-orange-500" />
                    Conversion
                  </label>
                  <Select value={filterConverted} onValueChange={(v) => setFilterConverted(v as typeof filterConverted)}>
                    <SelectTrigger aria-label="Conversion" className="w-full h-10 rounded-lg border-slate-200 bg-white text-slate-800 shadow-sm hover:border-orange-300 transition-colors">
                      <SelectValue placeholder="All leads" />
                    </SelectTrigger>
                    <SelectContent>
                      <SelectItem value="all">All leads</SelectItem>
                      <SelectItem value="active">
                        <span className="flex items-center gap-2">
                          <span className="w-2 h-2 rounded-full bg-blue-500" />
                          Active (not converted)
                        </span>
                      </SelectItem>
                      <SelectItem value="converted">
                        <span className="flex items-center gap-2">
                          <span className="w-2 h-2 rounded-full bg-emerald-500" />
                          Converted
                        </span>
                      </SelectItem>
                    </SelectContent>
                  </Select>
                </div>

                {/* Assignment Filter */}
                <div className="min-w-0">
                  <label className="flex items-center gap-2 text-[11px] font-semibold text-slate-500 uppercase tracking-wider mb-1.5">
                    <User className="w-3.5 h-3.5 text-orange-500" />
                    Assignment
                  </label>
                  <Select value={filterAssignment} onValueChange={setFilterAssignment}>
                    <SelectTrigger aria-label="Assignment" className="w-full h-10 rounded-lg border-slate-200 bg-white text-slate-800 shadow-sm hover:border-orange-300 transition-colors">
                      <SelectValue placeholder="All assignments" />
                    </SelectTrigger>
                    <SelectContent>
                      <SelectItem value="all">All assignments</SelectItem>
                      {currentUser?.id && (
                        <SelectItem value="me">
                          <span className="flex items-center gap-2">
                            <span className="flex h-5 w-5 items-center justify-center rounded-full bg-gradient-to-br from-indigo-500 to-purple-600 text-[10px] font-bold text-white">
                              {(currentUser.name?.[0] ?? '?').toUpperCase()}
                            </span>
                            Assigned to me
                          </span>
                        </SelectItem>
                      )}
                      <SelectItem value="unassigned">
                        <span className="flex items-center gap-2">
                          <UserCircle className="w-3.5 h-3.5 text-slate-500" />
                          Unassigned
                        </span>
                      </SelectItem>
                      {orgMembers
                        .filter((m) => m.userId !== currentUser?.id)
                        .map((m) => (
                          <SelectItem key={m.userId} value={m.userId}>
                            <span className="flex items-center gap-2">
                              <span className="flex h-5 w-5 items-center justify-center rounded-full bg-gradient-to-br from-indigo-500 to-purple-600 text-[10px] font-bold text-white">
                                {(m.name?.[0] ?? '?').toUpperCase()}
                              </span>
                              {m.name}
                            </span>
                          </SelectItem>
                        ))}
                    </SelectContent>
                  </Select>
                </div>

                {/* People or establishments, where the workspace has both */}
                {leadKinds.choose && (
                  <div className="min-w-0">
                    <label className="flex items-center gap-2 text-[11px] font-semibold text-slate-500 uppercase tracking-wider mb-1.5">
                      <Store className="w-3.5 h-3.5 text-orange-500" />
                      Kind
                    </label>
                    <Select value={filterKind} onValueChange={(v) => setFilterKind(v as typeof filterKind)}>
                      <SelectTrigger aria-label="Kind" className="w-full h-10 rounded-lg border-slate-200 bg-white text-slate-800 shadow-sm hover:border-orange-300 transition-colors">
                        <SelectValue placeholder="People and establishments" />
                      </SelectTrigger>
                      <SelectContent>
                        <SelectItem value="all">People and establishments</SelectItem>
                        <SelectItem value="person">
                          <span className="flex items-center gap-2"><UserRound className="w-3.5 h-3.5 text-slate-500" />People</span>
                        </SelectItem>
                        <SelectItem value="establishment">
                          <span className="flex items-center gap-2"><Store className="w-3.5 h-3.5 text-slate-500" />Establishments</span>
                        </SelectItem>
                      </SelectContent>
                    </Select>
                  </div>
                )}

                {/* Sales Tracker filters — one axis per Excel enum */}
                <div className="col-span-full pt-3 border-t border-slate-200/80">
                  <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-3 sm:gap-4">
                    <SalesTrackerFiltersHeader activeCount={activeSalesFilterCount} />
                    <SalesTrackerFilters value={salesFilters} onChange={patchSalesFilters} />
                  </div>
                </div>
              </div>
            </div>
          )}

          {/* Active Filter Pills */}
          {(activeFilterCount > 0 || searchQuery) && (
            <div className="mt-4 flex flex-wrap items-center gap-2">
              <span className="text-xs text-slate-500">Showing:</span>
              {searchQuery && (
                <span className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-full bg-slate-100 text-slate-700 text-xs font-medium border border-slate-200">
                  <Search className="w-3 h-3" />
                  &quot;{searchQuery}&quot;
                  <button type="button" onClick={() => setSearchQuery('')} aria-label="Clear search" className="-my-1 -mr-1.5 inline-flex h-6 w-6 shrink-0 items-center justify-center rounded-full transition-colors hover:bg-orange-100 hover:text-orange-600 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-orange-400">
                    <X className="w-3 h-3" />
                  </button>
                </span>
              )}
              {filterStatuses.map((status) => (
                <span key={status} className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-full bg-blue-50 text-blue-700 text-xs font-medium border border-blue-200">
                  <Tag className="w-3 h-3" />
                  {status}
                  <button
                    type="button"
                    onClick={() => setFilterStatuses((prev) => prev.filter((s) => s !== status))}
                    className="-my-1 -mr-1.5 inline-flex h-6 w-6 shrink-0 items-center justify-center rounded-full transition-colors hover:bg-blue-100 hover:text-blue-900 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-400"
                    aria-label={`Remove ${status} filter`}
                  >
                    <X className="w-3 h-3" />
                  </button>
                </span>
              ))}
              {filterSource !== 'all' && (
                <span className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-full bg-amber-50 text-amber-700 text-xs font-medium border border-amber-200">
                  <Sparkles className="w-3 h-3" />
                  {filterSource}
                  <button type="button" onClick={() => setFilterSource('all')} aria-label={`Remove ${filterSource} filter`} className="-my-1 -mr-1.5 inline-flex h-6 w-6 shrink-0 items-center justify-center rounded-full transition-colors hover:bg-amber-100 hover:text-amber-900 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-amber-400">
                    <X className="w-3 h-3" />
                  </button>
                </span>
              )}
              {filterConverted !== 'all' && (
                <span className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-full bg-emerald-50 text-emerald-700 text-xs font-medium border border-emerald-200">
                  <RefreshCw className="w-3 h-3" />
                  {filterConverted === 'converted' ? 'Converted' : 'Active'}
                  <button type="button" onClick={() => setFilterConverted('all')} aria-label={`Remove ${filterConverted === 'converted' ? 'Converted' : 'Active'} filter`} className="-my-1 -mr-1.5 inline-flex h-6 w-6 shrink-0 items-center justify-center rounded-full transition-colors hover:bg-emerald-100 hover:text-emerald-900 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-emerald-400">
                    <X className="w-3 h-3" />
                  </button>
                </span>
              )}
              {filterAssignment !== 'all' && (
                <span className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-full bg-indigo-50 text-indigo-700 text-xs font-medium border border-indigo-200">
                  <User className="w-3 h-3" />
                  {filterAssignment === 'me'
                    ? 'Assigned to me'
                    : filterAssignment === 'unassigned'
                      ? 'Unassigned'
                      : `Assigned to ${orgMembersById.get(filterAssignment)?.name ?? 'member'}`}
                  <button type="button" onClick={() => setFilterAssignment('all')} aria-label="Remove assignment filter" className="-my-1 -mr-1.5 inline-flex h-6 w-6 shrink-0 items-center justify-center rounded-full transition-colors hover:bg-indigo-100 hover:text-indigo-900 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-indigo-400">
                    <X className="w-3 h-3" />
                  </button>
                </span>
              )}
              {filterKind !== 'all' && (
                <span className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-full bg-violet-50 text-violet-700 text-xs font-medium border border-violet-200">
                  {filterKind === 'establishment' ? <Store className="w-3 h-3" /> : <UserRound className="w-3 h-3" />}
                  {filterKind === 'establishment' ? 'Establishments' : 'People'}
                  <button type="button" onClick={() => setFilterKind('all')} aria-label="Remove kind filter" className="-my-1 -mr-1.5 inline-flex h-6 w-6 shrink-0 items-center justify-center rounded-full transition-colors hover:bg-violet-100 hover:text-violet-900 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-violet-400">
                    <X className="w-3 h-3" />
                  </button>
                </span>
              )}
              <SalesTrackerFilterChips
                filters={salesFilters}
                onClear={(key) => patchSalesFilters({ [key]: EMPTY_SALES_TRACKER_FILTERS[key] })}
              />
              <span className="text-xs text-slate-500">
                {filteredLeads.length} of {totalCount} leads
              </span>
            </div>
          )}

          {/* No results message */}
          {filteredLeads.length === 0 && !listLoading && totalCount > 0 && (
            <div className="mt-4 flex items-center gap-3 p-4 rounded-xl bg-slate-50 border border-slate-200">
              <div className="w-10 h-10 rounded-full bg-white shadow-sm flex items-center justify-center">
                <Search className="w-5 h-5 text-slate-500" />
              </div>
              <div>
                <p className="text-sm font-medium text-slate-800">No leads match your filters</p>
                <p className="text-xs text-slate-500 mt-0.5">Try adjusting your search or filter criteria</p>
              </div>
              <Button variant="outline" size="sm" onClick={clearFilters} className="ml-auto border-slate-200 text-slate-700 hover:bg-white">
                Clear filters
              </Button>
            </div>
          )}
        </div>

        {!listLoading && listQuery.isError && listQuery.data !== undefined && (
          <LoadFailed stale what="Leads" error={listQuery.error} onRetry={() => { void fetchLeads(); }} retrying={listQuery.isFetching} className="mb-4" />
        )}
        {listLoading ? (
          <LeadsListSkeleton />
        ) : listQuery.isError && listQuery.data === undefined ? (
          <LoadFailed what="Leads" error={listQuery.error} onRetry={() => { void fetchLeads(); }} retrying={listQuery.isFetching} />
        ) : totalCount === 0 && listNarrowed ? (
          <div role="status" className="flex flex-col gap-3 rounded-xl border border-slate-200 bg-slate-50 p-4 sm:flex-row sm:items-center">
            <div className="flex h-10 w-10 shrink-0 items-center justify-center rounded-full bg-white shadow-sm">
              <Search className="h-5 w-5 text-slate-500" aria-hidden />
            </div>
            <div className="min-w-0">
              <p className="text-sm font-medium text-slate-800">{t('leadConversion.list.noMatch')}</p>
              {filterConverted === 'active' && (
                <p className="mt-0.5 text-xs text-slate-500">{t('leadConversion.list.hiddenConverted')}</p>
              )}
            </div>
            <div className="flex flex-wrap gap-2 sm:ml-auto">
              {filterConverted === 'active' && (
                <Button size="sm" onClick={() => setFilterConverted('all')}>
                  {t('leadConversion.list.searchAll')}
                </Button>
              )}
              <Button variant="outline" size="sm" onClick={clearFilters} className="border-slate-200 text-slate-700 hover:bg-white">
                {t('leadConversion.list.clear')}
              </Button>
            </div>
          </div>
        ) : totalCount === 0 ? (
          <div className="w-full">
            <div className="bg-white rounded-2xl border border-slate-200 shadow-sm overflow-hidden">
              {/* Gradient header */}
              <div className="relative overflow-hidden bg-gradient-to-br from-orange-500 via-amber-500 to-orange-400 px-8 py-10 text-center">
                <div className="absolute inset-0 bg-[radial-gradient(circle_at_30%_20%,rgba(255,255,255,0.2),transparent_50%)]" />
                <div className="absolute -top-10 -right-10 w-40 h-40 bg-white/10 rounded-full blur-2xl" />
                <div className="relative">
                  <div className="inline-flex items-center justify-center w-16 h-16 rounded-2xl bg-white/20 backdrop-blur-sm border border-white/30 shadow-lg mb-4">
                    <Users className="w-8 h-8 text-white" />
                  </div>
                  <h2 className="text-2xl font-bold text-white mb-2">Start Building Your Pipeline</h2>
                  <p className="text-white/80 max-w-md mx-auto">
                    Leads are potential customers who've shown interest. Track them here and convert them into contacts and deals.
                  </p>
                </div>
              </div>
              
              {/* Content */}
              <div className="px-8 py-6">
                <div className="grid sm:grid-cols-3 gap-4 mb-6">
                  <div className="text-center p-4 rounded-xl bg-slate-50 border border-slate-100">
                    <div className="w-10 h-10 rounded-lg bg-blue-100 flex items-center justify-center mx-auto mb-2">
                      <UserPlus className="w-5 h-5 text-blue-600" />
                    </div>
                    <p className="text-sm font-medium text-slate-800">Capture</p>
                    <p className="text-xs text-slate-500 mt-0.5">Add leads manually or via webhook</p>
                  </div>
                  <div className="text-center p-4 rounded-xl bg-slate-50 border border-slate-100">
                    <div className="w-10 h-10 rounded-lg bg-amber-100 flex items-center justify-center mx-auto mb-2">
                      <Target className="w-5 h-5 text-amber-600" />
                    </div>
                    <p className="text-sm font-medium text-slate-800">Qualify</p>
                    <p className="text-xs text-slate-500 mt-0.5">Score and track lead progress</p>
                  </div>
                  <div className="text-center p-4 rounded-xl bg-slate-50 border border-slate-100">
                    <div className="w-10 h-10 rounded-lg bg-emerald-100 flex items-center justify-center mx-auto mb-2">
                      <ArrowRightCircle className="w-5 h-5 text-emerald-600" />
                    </div>
                    <p className="text-sm font-medium text-slate-800">Convert</p>
                    <p className="text-xs text-slate-500 mt-0.5">Turn leads into contacts & deals</p>
                  </div>
                </div>
                
                <div className="flex flex-col sm:flex-row gap-3 justify-center">
                  <Button onClick={openCreate} className="gap-2 h-11 px-6 rounded-xl bg-gradient-to-r from-orange-500 to-amber-500 hover:from-orange-600 hover:to-amber-600 shadow-lg shadow-orange-200/50">
                    <Plus className="w-4 h-4" />
                    Add Your First Lead
                  </Button>
                  <Button onClick={() => navigate('/leads/import')} variant="outline" className="gap-2 h-11 px-6 rounded-xl border-slate-200">
                    <Upload className="w-4 h-4" />
                    Import from CSV
                  </Button>
                </div>
              </div>
            </div>
          </div>
        ) : filteredLeads.length === 0 ? (
          null /* No results message is shown in the filter panel above */
        ) : (
          <>
          {selectedIds.size > 0 && !isReadOnly && (
            <BulkActionsBar
              count={selectedIds.size}
              members={orgMembers}
              onClear={clearSelection}
              onBulkDelete={canDelete ? runBulkDelete : undefined}
              onBulkApply={runBulkApply}
              extra={<BulkTagButton entityType="lead" recordIds={Array.from(selectedIds)} what={`the ${selectedIds.size} chosen`} />}
            />
          )}
          <ViewTransition layout={view.layout}>
          {view.layout === 'list' ? (
            <RecordList
              label="Leads"
              items={filteredLeads}
              view={view}
              getKey={(l) => l.id}
              onOpen={openDetail}
              selected={(l) => selectedIds.has(l.id)}
              leading={(l) => (
                <span className="flex items-center gap-3">
                  {leadPick(l)}
                  <LeadAvatar lead={l} />
                </span>
              )}
              title={(l) => l.name}
              subtitle={(l) => (leadKindOf(l) === 'establishment'
                ? [establishmentSummary(l), l.contactPersonName].filter(Boolean).join(' · ')
                : [cardCompany(l), l.email].filter(Boolean).join(' · '))}
              columns={allLeadColumns.filter((c) => c.id !== 'email')}
            />
          ) : view.layout === 'table' ? (
            <RecordTable
              label="Leads"
              items={filteredLeads}
              view={view}
              getKey={(l) => l.id}
              onOpen={openDetail}
              selected={(l) => selectedIds.has(l.id)}
              columns={allLeadColumns}
            />
          ) : (
          <div className={`grid md:grid-cols-2 xl:grid-cols-3 ${gridDensity(view, 'gap-4', 'gap-3 2xl:grid-cols-4')}`}>
            {filteredLeads.map((lead, leadIndex) => (
              <LeadGalleryCard
                key={lead.id}
                lead={lead}
                index={leadIndex}
                company={cardCompany(lead)}
                assignee={lead.assignedToId ? orgMembersById.get(lead.assignedToId) ?? null : null}
                members={orgMembers}
                interactions={pageActivities.get(lead.id) ?? []}
                readOnly={isReadOnly}
                selected={selectedIds.has(lead.id)}
                selecting={selectedIds.size > 0}
                statusesUnavailable={statusesUnavailable}
                statusSync={statusSync}
                onOpen={openDetail}
                onToggleSelected={toggleSelected}
                onAssign={handleAssignLead}
                onQuickLog={handleQuickLogActivity}
                onSaved={(updated) => {
                  // Merge in place and deliberately do NOT re-apply the client
                  // filters: an auto status change could otherwise drop this card
                  // (and the popover the user is still typing in) out of a
                  // filtered list.
                  setLeads((prev) => prev.map((x) => (x.id === updated.id ? { ...x, ...updated } : x)));
                }}
              />
            ))}
          </div>
          )}
          </ViewTransition>
          <DataPagination
            currentPage={currentPage}
            totalPages={totalPages}
            totalCount={totalCount}
            pageSize={pageSize}
            onPageChange={handlePageChange}
            onPageSizeChange={handlePageSizeChange}
            className="mt-6"
          />
          </>
        )}
        </main>
      </PageEnter>

      <QuickAddLeadDialog
        open={quickAddOpen}
        onOpenChange={setQuickAddOpen}
        onSubmit={handleQuickAddSubmit}
        onOpenFullEditor={openFullEditor}
        statusOptions={statusOptions}
        sourceOptions={sourceOptions}
        companies={companies}
      />

      <AddLeadDialog
        open={dialogOpen}
        onOpenChange={setDialogOpen}
        editingLead={editingLead}
        form={form}
        setForm={setForm}
        companies={companies}
        contacts={contacts}
        sourceOptions={sourceOptions}
        statusOptions={statusOptions}
        onSubmit={handleSubmit}
        saving={saving}
      />

      {/* Enhanced Convert Lead Dialog */}
      <Dialog open={!!convertDialogLead} onOpenChange={(open) => !open && setConvertDialogLead(null)}>
        <DialogContent className="sm:max-w-[580px] p-0 gap-0 overflow-hidden">
          {/* Gradient Header */}
          <div className="relative overflow-hidden">
            {/* Animated background gradients */}
            <div className="absolute inset-0 bg-gradient-to-br from-emerald-600 via-emerald-500 to-teal-400" />
            <div className="absolute inset-0 bg-[radial-gradient(circle_at_30%_20%,rgba(255,255,255,0.2),transparent_50%)]" />
            <div className="absolute -top-10 -right-10 w-40 h-40 bg-white/10 rounded-full blur-2xl" />
            <div className="absolute -bottom-10 -left-10 w-32 h-32 bg-teal-300/30 rounded-full blur-2xl" />
            
            {/* Header content */}
            <div className="relative px-6 py-5">
              <div className="flex items-center gap-4">
                <div className="flex items-center justify-center w-12 h-12 rounded-xl bg-white/20 backdrop-blur-sm border border-white/30 shadow-lg">
                  <RefreshCw className="w-6 h-6 text-white" />
                </div>
                <div>
                  <DialogTitle className="text-xl font-bold text-white tracking-tight">
                    Convert Lead
                  </DialogTitle>
                  <p className="text-white/80 text-sm mt-0.5">
                    {convertPlace
                      ? <>Turn <span className="font-semibold">{convertDialogLead?.name}</span> into a company, its contact person and a deal</>
                      : <>Qualify <span className="font-semibold">{convertDialogLead?.name}</span> into a contact, company, or deal</>}
                  </p>
                </div>
              </div>
              
              {/* Conversion flow visualization */}
              <div className="mt-5 flex flex-wrap items-center justify-center gap-x-2 gap-y-2 bg-white/10 backdrop-blur-sm rounded-xl px-4 py-3 border border-white/20">
                <div className="flex items-center gap-1.5 text-white/90">
                  <div className="w-8 h-8 rounded-lg bg-white/20 flex items-center justify-center">
                    {convertPlace ? <Store className="w-4 h-4" /> : <User className="w-4 h-4" />}
                  </div>
                  <span className="text-sm font-medium">{convertPlace ? 'Establishment' : 'Lead'}</span>
                </div>
                <ArrowRight className="w-5 h-5 text-white/60 mx-1" />
                {convertPlace && (
                  <>
                    <div className="flex items-center gap-1.5 text-white">
                      <div className="w-8 h-8 rounded-lg bg-white/30 flex items-center justify-center">
                        <Building2 className="w-4 h-4" />
                      </div>
                      <span className="text-sm font-medium">Company</span>
                    </div>
                    <span className="text-white/40 text-sm">+</span>
                  </>
                )}
                <div className={`flex min-w-0 items-center gap-1.5 transition-all ${convertForm.createContact || convertForm.existingContactId ? 'text-white' : 'text-white/40'}`}>
                  <div className={`w-8 h-8 shrink-0 rounded-lg flex items-center justify-center transition-all ${convertForm.createContact || convertForm.existingContactId ? 'bg-white/30' : 'bg-white/10'}`}>
                    <Users className="w-4 h-4" />
                  </div>
                  {/* "Contact" for both: with a deal too, "Contact person" did not fit beside the establishment. */}
                  <span className="truncate text-sm font-medium">Contact</span>
                </div>
                {!convertPlace && convertForm.createNewCompany && (
                  <>
                    <span className="text-white/40 text-sm">+</span>
                    <div className="flex items-center gap-1.5 text-white">
                      <div className="w-8 h-8 rounded-lg bg-white/30 flex items-center justify-center">
                        <Building2 className="w-4 h-4" />
                      </div>
                      <span className="text-sm font-medium">Company</span>
                    </div>
                  </>
                )}
                {convertForm.createDeal && (
                  <>
                    <span className="text-white/40 text-sm">+</span>
                    <div className="flex items-center gap-1.5 text-white">
                      <div className="w-8 h-8 rounded-lg bg-white/30 flex items-center justify-center">
                        <Handshake className="w-4 h-4" />
                      </div>
                      <span className="text-sm font-medium">Deal</span>
                    </div>
                  </>
                )}
                {welcomeGoes && (
                  <>
                    <span className="text-white/40 text-sm">+</span>
                    <div className="flex items-center gap-1.5 text-white">
                      <div className="w-8 h-8 rounded-lg bg-white/30 flex items-center justify-center">
                        <MessageSquareHeart className="w-4 h-4" />
                      </div>
                      <span className="text-sm font-medium">Welcome</span>
                    </div>
                  </>
                )}
              </div>
            </div>
          </div>

          {/* Form Content */}
          {convertOptionsLoading ? (
            <div className="py-12 text-center">
              <div className="inline-flex items-center justify-center w-12 h-12 rounded-full bg-emerald-100 mb-3">
                <RefreshCw className="w-6 h-6 text-emerald-600 animate-spin" />
              </div>
              <p className="text-slate-600 text-sm">Loading conversion options…</p>
            </div>
          ) : (
            <form id="convert-lead-form" onSubmit={handleConvert} className="flex flex-col">
              {/* Scrollable content area */}
              <div className="p-6 space-y-5 max-h-[50vh] overflow-y-auto">
              {/* What is conversion? - Info card */}
              <div className="bg-gradient-to-r from-slate-50 to-emerald-50/30 rounded-xl p-4 border border-slate-100">
                <div className="flex gap-3">
                  <div className="shrink-0 w-8 h-8 rounded-lg bg-emerald-100 flex items-center justify-center">
                    <Info className="w-4 h-4 text-emerald-600" />
                  </div>
                  <div className="space-y-2 text-sm">
                    <p className="font-medium text-slate-700">What does conversion do?</p>
                    <p className="text-slate-600">
                      Conversion qualifies an <strong className="text-slate-700">unqualified lead</strong> into active records you can work with.
                    </p>
                    <ul className="space-y-1.5 text-slate-600">
                      {convertPlace ? (
                        <>
                          <li className="flex items-start gap-2">
                            <CheckCircle2 className="w-4 h-4 text-emerald-500 mt-0.5 shrink-0" />
                            <span><strong className="text-slate-700">Company</strong> — The establishment itself, already kept as a company</span>
                          </li>
                          <li className="flex items-start gap-2">
                            <CircleDot className="w-4 h-4 text-purple-500 mt-0.5 shrink-0" />
                            <span><strong className="text-slate-700">Contact</strong> — The person you speak to there, when you have their email</span>
                          </li>
                        </>
                      ) : (
                        <>
                      <li className="flex items-start gap-2">
                        <CheckCircle2 className="w-4 h-4 text-emerald-500 mt-0.5 shrink-0" />
                        <span><strong className="text-slate-700">Contact</strong> — The qualified person you'll engage with</span>
                      </li>
                      <li className="flex items-start gap-2">
                        <CircleDot className="w-4 h-4 text-purple-500 mt-0.5 shrink-0" />
                        <span><strong className="text-slate-700">Company</strong> — Their organization, if applicable</span>
                      </li>
                        </>
                      )}
                      <li className="flex items-start gap-2">
                        <CircleDot className="w-4 h-4 text-amber-500 mt-0.5 shrink-0" />
                        <span><strong className="text-slate-700">Deal</strong> — A sales opportunity, if there's potential revenue</span>
                      </li>
                    </ul>
                  </div>
                </div>
              </div>

              {/* Contact Section - Primary */}
              <div className="space-y-3">
                <div className="flex items-center gap-2">
                  <div className="w-6 h-6 rounded-md bg-emerald-100 flex items-center justify-center">
                    <Users className="w-3.5 h-3.5 text-emerald-600" />
                  </div>
                  <span className="text-sm font-semibold text-slate-700">{convertPlace ? 'Contact person' : 'Contact'}</span>
                  <span className="text-xs bg-emerald-100 text-emerald-700 px-2 py-0.5 rounded-full font-medium">{convertPlace ? 'Optional' : 'Typical'}</span>
                </div>

                {convertPlace && (!convertPersonEmail || !convertPersonName) ? (
                  // Offered only with a name and an email: a contact is someone the team can write to.
                  <p className="rounded-xl border border-dashed border-slate-200 bg-slate-50 p-4 text-xs text-slate-600">
                    {convertPersonName
                      ? <>Add {convertPersonName}’s email to the lead to make them a contact. The company and a deal can be made now.</>
                      : convertPersonEmail
                        ? <>Add the contact person’s name to the lead to make them a contact. The company and a deal can be made now.</>
                        : <>No contact person with a name and an email yet. The company and a deal can be made now.</>}
                  </p>
                ) : (
                <button
                  type="button"
                  aria-pressed={convertForm.createContact}
                  // For an establishment, pressed again it is taken off, and it converts to a deal
                  // alone; a person always becomes a contact, this one or one picked below.
                  onClick={() => setConvertForm((f) => ({ ...f, createContact: convertPlace ? !f.createContact : true, existingContactId: undefined }))}
                  className={`w-full flex items-center gap-3 p-4 rounded-xl border-2 transition-all text-left ${
                    convertForm.createContact
                      ? 'border-emerald-400 bg-emerald-50 shadow-sm'
                      : 'border-slate-100 bg-white hover:border-slate-200 hover:bg-slate-50/50'
                  }`}
                >
                  <div className={`w-10 h-10 rounded-lg flex items-center justify-center transition-all ${
                    convertForm.createContact ? 'bg-emerald-500 text-white' : 'bg-slate-100 text-slate-500'
                  }`}>
                    <UserPlus className="w-5 h-5" />
                  </div>
                  <div className="flex-1 min-w-0">
                    <p className={`font-medium ${convertForm.createContact ? 'text-emerald-800' : 'text-slate-700'}`}>
                      {convertPlace ? `Make ${convertPersonName || 'the contact person'} a contact` : 'Create new contact'}
                    </p>
                    <p className="text-xs text-slate-500 mt-0.5">
                      {convertPlace ? `${convertPersonEmail}, linked to ${convertDialogLead?.name}` : `From lead: ${convertDialogLead?.email}`}
                    </p>
                  </div>
                  {convertForm.createContact && <Check className="w-5 h-5 text-emerald-600 shrink-0" />}
                </button>
                )}

                {convertOptions.contacts.length > 0 && (
                  <div className="relative">
                    <div className="absolute inset-0 flex items-center" aria-hidden>
                      <div className="w-full border-t border-slate-200" />
                    </div>
                    <div className="relative flex justify-center">
                      <span className="bg-white px-2 text-xs text-slate-500">or use existing</span>
                    </div>
                  </div>
                )}

                {!convertForm.createContact && convertOptions.contacts.length > 0 && (
                  <Select
                    value={convertForm.existingContactId || 'none'}
                    onValueChange={(v) => setConvertForm((f) => ({ ...f, existingContactId: v === 'none' ? undefined : v, createContact: false }))}
                  >
                    <SelectTrigger className="h-11 bg-slate-50/50 border-slate-200">
                      <SelectValue placeholder="Select existing contact" />
                    </SelectTrigger>
                    <SelectContent>
                      <SelectItem value="none">— Select a contact —</SelectItem>
                      {convertOptions.contacts.map((c) => (
                        <SelectItem key={c.id} value={c.id}>
                          <span className="flex items-center gap-2">
                            <Users className="w-3.5 h-3.5 text-slate-500" />
                            {c.name} {c.email ? `(${c.email})` : ''}
                          </span>
                        </SelectItem>
                      ))}
                    </SelectContent>
                  </Select>
                )}
              </div>

              {/* Company Section - Optional */}
              <div className="space-y-3">
                <div className="flex items-center gap-2">
                  <div className="w-6 h-6 rounded-md bg-purple-100 flex items-center justify-center">
                    <Building2 className="w-3.5 h-3.5 text-purple-600" />
                  </div>
                  <span className="text-sm font-semibold text-slate-700">Company</span>
                  <span className="text-xs bg-slate-100 text-slate-500 px-2 py-0.5 rounded-full font-medium">Optional</span>
                </div>
                
                {convertPlace && convertDialogLead?.companyId ? (
                  <div className="flex items-center gap-3 rounded-xl border-2 border-purple-200 bg-purple-50/60 p-4">
                    <div className="flex h-10 w-10 items-center justify-center rounded-lg bg-purple-500 text-white">
                      <Store className="h-5 w-5" />
                    </div>
                    <div className="min-w-0 flex-1">
                      <p className="font-medium text-purple-800">{companyName(convertDialogLead)}</p>
                      <p className="mt-0.5 text-xs text-slate-500">The establishment’s company. Pick another below to link to it instead.</p>
                    </div>
                  </div>
                ) : (
                <button
                  type="button"
                  onClick={() => setConvertForm((f) => ({ ...f, createNewCompany: !f.createNewCompany, existingCompanyId: undefined }))}
                  className={`w-full flex items-center gap-3 p-4 rounded-xl border-2 transition-all text-left ${
                    convertForm.createNewCompany
                      ? 'border-purple-400 bg-purple-50 shadow-sm'
                      : 'border-slate-100 bg-white hover:border-slate-200 hover:bg-slate-50/50'
                  }`}
                >
                  <div className={`w-10 h-10 rounded-lg flex items-center justify-center transition-all ${
                    convertForm.createNewCompany ? 'bg-purple-500 text-white' : 'bg-slate-100 text-slate-500'
                  }`}>
                    <Building2 className="w-5 h-5" />
                  </div>
                  <div className="flex-1 min-w-0">
                    <p className={`font-medium ${convertForm.createNewCompany ? 'text-purple-800' : 'text-slate-700'}`}>Create new company</p>
                    <p className="text-xs text-slate-500 mt-0.5">For B2B relationships and organization tracking</p>
                  </div>
                  {convertForm.createNewCompany && <Check className="w-5 h-5 text-purple-600 shrink-0" />}
                </button>
                )}

                {convertForm.createNewCompany && (
                  <div className="pl-4 border-l-2 border-purple-200">
                    <Label htmlFor="convert-company-name" className="text-sm text-slate-600">Company name</Label>
                    <Input
                      id="convert-company-name"
                      value={convertForm.newCompanyName}
                      onChange={(e) => setConvertForm((f) => ({ ...f, newCompanyName: e.target.value }))}
                      placeholder={convertDialogLead?.companyId ? companies.find((c) => c.id === convertDialogLead?.companyId)?.name : convertDialogLead?.name}
                      className="mt-1.5 h-10 bg-white"
                    />
                  </div>
                )}

                {!convertForm.createNewCompany && companies.length > 0 && (
                  <>
                    <div className="relative">
                      <div className="absolute inset-0 flex items-center" aria-hidden>
                        <div className="w-full border-t border-slate-200" />
                      </div>
                      <div className="relative flex justify-center">
                        <span className="bg-white px-2 text-xs text-slate-500">or link to existing</span>
                      </div>
                    </div>
                    <Select
                      value={convertForm.existingCompanyId || 'none'}
                      onValueChange={(v) => setConvertForm((f) => ({ ...f, existingCompanyId: v === 'none' ? undefined : v }))}
                    >
                      <SelectTrigger className="h-10 bg-slate-50/50 border-slate-200">
                        <SelectValue placeholder="Select existing company" />
                      </SelectTrigger>
                      <SelectContent>
                        <SelectItem value="none">— Use lead's company if set —</SelectItem>
                        {companies.map((c) => (
                          <SelectItem key={c.id} value={c.id}>
                            <span className="flex items-center gap-2">
                              <Building2 className="w-3.5 h-3.5 text-slate-500" />
                              {c.name}
                            </span>
                          </SelectItem>
                        ))}
                      </SelectContent>
                    </Select>
                  </>
                )}
              </div>

              {/* Deal Section - Optional */}
              <div className="space-y-3">
                <div className="flex items-center gap-2">
                  <div className="w-6 h-6 rounded-md bg-amber-100 flex items-center justify-center">
                    <Handshake className="w-3.5 h-3.5 text-amber-600" />
                  </div>
                  <span className="text-sm font-semibold text-slate-700">Deal / Opportunity</span>
                  <span className="text-xs bg-slate-100 text-slate-500 px-2 py-0.5 rounded-full font-medium">Optional</span>
                </div>
                
                <button
                  type="button"
                  onClick={() => setConvertForm((f) => ({ ...f, createDeal: !f.createDeal, existingDealId: undefined }))}
                  className={`w-full flex items-center gap-3 p-4 rounded-xl border-2 transition-all text-left ${
                    convertForm.createDeal
                      ? 'border-amber-400 bg-amber-50 shadow-sm'
                      : 'border-slate-100 bg-white hover:border-slate-200 hover:bg-slate-50/50'
                  }`}
                >
                  <div className={`w-10 h-10 rounded-lg flex items-center justify-center transition-all ${
                    convertForm.createDeal ? 'bg-amber-500 text-white' : 'bg-slate-100 text-slate-500'
                  }`}>
                    <Handshake className="w-5 h-5" />
                  </div>
                  <div className="flex-1 min-w-0">
                    <p className={`font-medium ${convertForm.createDeal ? 'text-amber-800' : 'text-slate-700'}`}>Create new deal</p>
                    <p className="text-xs text-slate-500 mt-0.5">Track this as a sales opportunity with potential revenue</p>
                  </div>
                  {convertForm.createDeal && <Check className="w-5 h-5 text-amber-600 shrink-0" />}
                </button>

                {convertForm.createDeal && (
                  <div className="pl-4 border-l-2 border-amber-200 space-y-3">
                    <div>
                      <Label htmlFor="convert-deal-name" className="text-sm text-slate-600">Deal name</Label>
                      <Input
                        id="convert-deal-name"
                        value={convertForm.dealName}
                        onChange={(e) => setConvertForm((f) => ({ ...f, dealName: e.target.value }))}
                        placeholder={convertDialogLead?.name}
                        className="mt-1.5 h-10 bg-white"
                      />
                    </div>
                    <div>
                      <Label htmlFor="convert-deal-value" className="text-sm text-slate-600">Deal value</Label>
                      <div className="mt-1.5 flex gap-2">
                        <Input
                          id="convert-deal-value"
                          value={convertForm.dealValue}
                          onChange={(e) => setConvertForm((f) => ({ ...f, dealValue: e.target.value }))}
                          inputMode="decimal"
                          placeholder="e.g. 10'000"
                          className="h-10 flex-1 bg-white"
                        />
                        {/* The currency the new deal is priced in: the workspace's unless another is picked. */}
                        <Select
                          value={convertForm.dealCurrency || money.currency}
                          onValueChange={(v) => setConvertForm((f) => ({ ...f, dealCurrency: v }))}
                        >
                          <SelectTrigger aria-label="Deal currency" className="h-10 w-28 bg-white">
                            <SelectValue />
                          </SelectTrigger>
                          <SelectContent>
                            {currencyOptions(convertForm.dealCurrency || money.currency).map((c) => (
                              <SelectItem key={c.code} value={c.code}>{c.code}</SelectItem>
                            ))}
                          </SelectContent>
                        </Select>
                      </div>
                    </div>
                    {convertOptions.pipelines.length > 0 && (
                      <div>
                        <Label className="text-sm text-slate-600">Pipeline & Stage</Label>
                        <div className="flex gap-2 mt-1.5">
                          <Select
                            value={convertForm.pipelineId || convertOptions.pipelines[0]?.id}
                            onValueChange={(v) => {
                              if (!v) return;
                              const p = convertOptions.pipelines.find((x) => x.id === v);
                              setConvertForm((f) => ({ ...f, pipelineId: v, dealStageId: p ? openingStage(p)?.id : undefined }));
                            }}
                          >
                            <SelectTrigger className="flex-1 h-10 bg-white">
                              <SelectValue />
                            </SelectTrigger>
                            <SelectContent>
                              {convertOptions.pipelines.map((p) => (
                                <SelectItem key={p.id} value={p.id}>{p.name}</SelectItem>
                              ))}
                            </SelectContent>
                          </Select>
                          <Select
                            value={convertForm.dealStageId || defaultConvertStageId}
                            // An empty value comes while the stages change with the pipeline:
                            // sent, the server refused the whole conversion over it.
                            onValueChange={(v) => { if (v) setConvertForm((f) => ({ ...f, dealStageId: v })); }}
                          >
                            <SelectTrigger className="flex-1 h-10 bg-white">
                              <SelectValue />
                            </SelectTrigger>
                            <SelectContent>
                              {convertStageList.map((s) => (
                                <SelectItem key={s.id} value={s.id}>{s.name}</SelectItem>
                              ))}
                            </SelectContent>
                          </Select>
                        </div>
                      </div>
                    )}
                    {convertStageList.length === 0 && (
                      <div>
                        <Label className="text-sm text-slate-600">Stage</Label>
                        <Select
                          value={convertForm.dealStage || 'Qualification'}
                          onValueChange={(v) => setConvertForm((f) => ({ ...f, dealStage: v }))}
                        >
                          <SelectTrigger aria-label="Stage" className="mt-1.5 h-10 bg-white">
                            <SelectValue />
                          </SelectTrigger>
                          <SelectContent>
                            {['Qualification', 'Proposal', 'Negotiation', 'Closed Won', 'Closed Lost'].map((s) => (
                              <SelectItem key={s} value={s}>{s}</SelectItem>
                            ))}
                          </SelectContent>
                        </Select>
                      </div>
                    )}
                  </div>
                )}

                {!convertForm.createDeal && convertOptions.deals.length > 0 && (
                  <>
                    <div className="relative">
                      <div className="absolute inset-0 flex items-center" aria-hidden>
                        <div className="w-full border-t border-slate-200" />
                      </div>
                      <div className="relative flex justify-center">
                        <span className="bg-white px-2 text-xs text-slate-500">or attach to existing</span>
                      </div>
                    </div>
                    <Select
                      value={convertForm.existingDealId || 'none'}
                      onValueChange={(v) => setConvertForm((f) => ({ ...f, existingDealId: v === 'none' ? undefined : v }))}
                    >
                      <SelectTrigger className="h-10 bg-slate-50/50 border-slate-200">
                        <SelectValue placeholder="Attach to existing deal" />
                      </SelectTrigger>
                      <SelectContent>
                        <SelectItem value="none">— None —</SelectItem>
                        {convertOptions.deals.map((d) => (
                          <SelectItem key={d.id} value={d.id}>
                            <span className="flex items-center gap-2">
                              <Handshake className="w-3.5 h-3.5 text-slate-500" />
                              {d.name} ({money.formatDeal(d)})
                            </span>
                          </SelectItem>
                        ))}
                      </SelectContent>
                    </Select>
                  </>
                )}
              </div>

              {showWelcomeChoice && (
                <ConvertWelcomeChoice
                  draft={welcome}
                  onChange={setWelcome}
                  settings={onboardingSettings}
                  on={welcomeGoes}
                  blocked={welcomeBlocked}
                  dealName={welcomeDealName}
                  onTurnOn={turnWelcomeOn}
                />
              )}

              </div>
              {/* Action Buttons - fixed at bottom */}
              <div className="flex items-center gap-3 px-6 pb-6 pt-4 border-t border-slate-100">
                <Button
                  type="button"
                  variant="outline"
                  onClick={() => setConvertDialogLead(null)}
                  className="flex-1 h-11 border-slate-200 text-slate-600 hover:bg-slate-50"
                >
                  Cancel
                </Button>
                <Button
                  type="submit"
                  disabled={converting || !convertChoiceMade || (welcomeGoes && welcomeLanguageProblem(welcome, onboardingSettings) !== null)}
                  className="flex-[2] h-11 bg-gradient-to-r from-emerald-600 to-teal-500 hover:from-emerald-700 hover:to-teal-600 text-white font-medium shadow-lg shadow-emerald-200/50 transition-all disabled:opacity-50"
                >
                  {converting ? (
                    <span className="flex items-center gap-2">
                      <RefreshCw className="w-4 h-4 animate-spin" />
                      Converting…
                    </span>
                  ) : (
                    <span className="flex items-center gap-2">
                      <ArrowRightCircle className="w-4 h-4" />
                      {welcomeGoes ? 'Preview welcome & convert' : convertPlace ? 'Convert establishment' : 'Convert Lead'}
                    </span>
                  )}
                </Button>
              </div>
            </form>
          )}

          {/* Footer tip */}
          <div className="px-6 py-3 bg-gradient-to-r from-slate-50 to-emerald-50/30 border-t border-slate-100">
            <p className="text-xs text-slate-500 flex items-center gap-2">
              <span className="flex items-center justify-center w-4 h-4 rounded-full bg-emerald-100 text-emerald-500 text-[10px]">💡</span>
              The lead can be marked as converted. Organization ownership stays the same.
            </p>
          </div>
        </DialogContent>
      </Dialog>

      <WelcomeConfirmDialog
        open={welcomeConfirm && Boolean(convertDialogLead)}
        onOpenChange={(open) => { if (!open && !converting) setWelcomeConfirm(false); }}
        request={welcomePreview}
        recipient={convertDialogLead ? convertRecipient(convertDialogLead) : {}}
        confirmLabel="Convert & send welcome"
        busy={converting}
        onConfirm={() => { void handleConvert({ preventDefault: () => {} } as React.FormEvent); }}
      />
      <WelcomeProgressDialog
        dealId={welcomeProgress?.dealId ?? null}
        personName={welcomeProgress?.name ?? ''}
        request={welcomeProgress?.request ?? null}
        onClose={() => setWelcomeProgress(null)}
      />
    </div>
  );
}
