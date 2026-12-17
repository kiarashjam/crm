import type { Lead, LeadKind, PagedResult, PaginationParams } from './types';
import { appendFlexFilters, type FlexFilters } from './flexFilters';
import type { ContactRelationship } from './relationships';
import { mockLeads } from './mockData';
import { servesDemoData, authFetchJson, authFetch, type RequestOptions } from './apiClient';
import { createMockStore, demoPatch, mockId } from './mockStore';
import { ensureDemoPersonContacts, getContacts } from './contacts';
import { QUALIFIED_OR_BEYOND, statusIn } from '@/app/pages/leads/leadStatusSync';
import { applyPipelinePatch } from '@/app/pages/leads/leadPipeline';

function delay(ms: number): Promise<void> {
  return new Promise((r) => setTimeout(r, ms));
}

const leadStore = createMockStore<Lead>({
  storageKey: 'crm.mock.leads.v1',
  seed: mockLeads,
  idOf: (l) => l.id,
});

export type LeadRaw = {
  id: string;
  kind?: string | null;
  name: string;
  email?: string | null;
  phone?: string | null;
  language?: string | null;
  companyId?: string | null;
  companyName?: string | null;
  source?: string | null;
  status: string;
  leadSourceId?: string | null;
  leadStatusId?: string | null;
  leadScore?: number | null;
  lastContactedAt?: string | null;
  description?: string | null;
  lifecycleStage?: string | null;
  isConverted?: boolean;
  convertedAtUtc?: string | null;
  convertedToContactId?: string | null;
  convertedToDealId?: string | null;
  createdAtUtc?: string | null;
  assignedToUserId?: string | null;
  assignedToName?: string | null;
  pipelineState?: string | null;
  jobTitle?: string | null;
  country?: string | null;
  industry?: string | null;
  companySize?: string | null;
  firstResponseAtUtc?: string | null;
  firstResponseDueAtUtc?: string | null;
  slaBreached?: boolean;
  queueId?: string | null;
  territoryId?: string | null;
  emailOpenCount?: number;
  enrichedDomain?: string | null;
  scoreIsManual?: boolean;
  referredByContactId?: string | null;
  referredByContactName?: string | null;
  relationships?: ContactRelationship[] | null;
  establishmentType?: string | null;
  addressLine?: string | null;
  postalCode?: string | null;
  city?: string | null;
  website?: string | null;
  seats?: number | null;
  contactPersonName?: string | null;
  contactPersonRole?: string | null;
  contactPersonEmail?: string | null;
  contactPersonPhone?: string | null;
  version?: string | null;
};

export function mapLead(d: LeadRaw): Lead {
  return {
    id: d.id,
    kind: d.kind === 'establishment' ? 'establishment' : 'person',
    name: d.name,
    email: d.email ?? '',
    phone: d.phone ?? undefined,
    language: d.language ?? undefined,
    companyId: d.companyId ?? undefined,
    companyName: d.companyName ?? undefined,
    source: d.source ?? undefined,
    status: d.status,
    leadSourceId: d.leadSourceId ?? undefined,
    leadStatusId: d.leadStatusId ?? undefined,
    leadScore: d.leadScore ?? undefined,
    lastContactedAt: d.lastContactedAt ?? undefined,
    description: d.description ?? undefined,
    lifecycleStage: d.lifecycleStage ?? undefined,
    isConverted: d.isConverted ?? false,
    convertedAtUtc: d.convertedAtUtc ?? undefined,
    convertedToContactId: d.convertedToContactId ?? undefined,
    convertedToDealId: d.convertedToDealId ?? undefined,
    createdAtUtc: d.createdAtUtc ?? undefined,
    assignedToId: d.assignedToUserId ?? undefined,
    assignedToName: d.assignedToName ?? undefined,
    pipelineState: d.pipelineState ?? undefined,
    jobTitle: d.jobTitle ?? undefined,
    country: d.country ?? undefined,
    industry: d.industry ?? undefined,
    companySize: d.companySize ?? undefined,
    firstResponseAtUtc: d.firstResponseAtUtc ?? undefined,
    firstResponseDueAtUtc: d.firstResponseDueAtUtc ?? undefined,
    slaBreached: d.slaBreached ?? false,
    queueId: d.queueId ?? undefined,
    territoryId: d.territoryId ?? undefined,
    emailOpenCount: d.emailOpenCount ?? 0,
    enrichedDomain: d.enrichedDomain ?? undefined,
    scoreIsManual: d.scoreIsManual ?? false,
    referredByContactId: d.referredByContactId ?? undefined,
    referredByContactName: d.referredByContactName ?? undefined,
    relationships: d.relationships?.length ? d.relationships : undefined,
    establishmentType: d.establishmentType ?? undefined,
    addressLine: d.addressLine ?? undefined,
    postalCode: d.postalCode ?? undefined,
    city: d.city ?? undefined,
    website: d.website ?? undefined,
    seats: d.seats ?? undefined,
    contactPersonName: d.contactPersonName ?? undefined,
    contactPersonRole: d.contactPersonRole ?? undefined,
    contactPersonEmail: d.contactPersonEmail ?? undefined,
    contactPersonPhone: d.contactPersonPhone ?? undefined,
    version: d.version ?? undefined,
  };
}

interface ApiPagedResult<T> {
  items: T[];
  totalCount: number;
  page: number;
  pageSize: number;
  totalPages: number;
  hasNextPage: boolean;
  hasPreviousPage: boolean;
}

export interface LeadListParams extends PaginationParams {
  status?: string;
  source?: string;
  converted?: 'all' | 'active' | 'converted';
  /** People or establishments alone; left out (or 'all'), both. */
  kind?: 'all' | 'person' | 'establishment';
  /** A field of the lead's, or a custom field's key after "cf:". */
  sortBy?: 'name' | 'email' | 'status' | 'createdAt' | `cf:${string}`;
  sortDir?: 'asc' | 'desc';
  /** Conditions on the leads' tags and custom fields (the server applies them; demo data has none). */
  flex?: FlexFilters;
}

export interface LeadStats {
  total: number;
  converted: number;
  active: number;
  newLeads: number;
  contacted: number;
  qualified: number;
  conversionRate: number;
  thisWeek: number;
  hotLeads: number;
}

function applyMockLeadFilters(leads: Lead[], params: LeadListParams): Lead[] {
  let result = [...leads];
  const { search, status, source, converted, kind, sortBy = 'createdAt', sortDir = 'desc' } = params;

  if (search?.trim()) {
    const q = search.trim().toLowerCase();
    result = result.filter(
      (l) =>
        l.name.toLowerCase().includes(q) ||
        l.email.toLowerCase().includes(q) ||
        (l.phone && l.phone.includes(q)),
    );
  }
  if (status && status !== 'all') {
    result = result.filter((l) => l.status === status);
  }
  if (source && source !== 'all') {
    result = result.filter((l) => l.source === source);
  }
  if (converted === 'converted') {
    result = result.filter((l) => l.isConverted);
  } else if (converted === 'active') {
    result = result.filter((l) => !l.isConverted);
  }
  if (kind && kind !== 'all') {
    result = result.filter((l) => (l.kind ?? 'person') === kind);
  }

  const toTs = (value?: string) => {
    if (!value) return Number.NEGATIVE_INFINITY;
    const ts = Date.parse(value);
    return Number.isNaN(ts) ? Number.NEGATIVE_INFINITY : ts;
  };

  result.sort((a, b) => {
    let cmp: number;
    switch (sortBy) {
      case 'email':
        cmp = a.email.localeCompare(b.email, undefined, { sensitivity: 'base' });
        break;
      case 'status':
        cmp = a.status.localeCompare(b.status, undefined, { sensitivity: 'base' });
        break;
      case 'createdAt':
        cmp = toTs(a.createdAtUtc) - toTs(b.createdAtUtc);
        break;
      default:
        cmp = a.name.localeCompare(b.name, undefined, { sensitivity: 'base' });
    }
    if (cmp === 0) cmp = a.name.localeCompare(b.name, undefined, { sensitivity: 'base' });
    return sortDir === 'asc' ? cmp : -cmp;
  });

  return result;
}

/** Get leads with pagination, search, filters, and sorting. */
export async function getLeadsPaged(params: LeadListParams = {}, req?: RequestOptions): Promise<PagedResult<Lead>> {
  const {
    page = 1,
    pageSize = 20,
    search,
    status,
    source,
    converted,
    kind,
    sortBy = 'createdAt',
    sortDir = 'desc',
    flex,
  } = params;

  if (!servesDemoData()) {
    const queryParams = new URLSearchParams({
      page: String(page),
      pageSize: String(pageSize),
      sortBy,
      sortDir,
    });
    if (search?.trim()) queryParams.set('search', search.trim());
    if (status && status !== 'all') queryParams.set('status', status);
    if (source && source !== 'all') queryParams.set('source', source);
    if (converted && converted !== 'all') queryParams.set('converted', converted);
    if (kind && kind !== 'all') queryParams.set('kind', kind);
    appendFlexFilters(queryParams, flex);

    const result = await authFetchJson<ApiPagedResult<LeadRaw>>(`/api/leads?${queryParams}`, req);
    return {
      items: Array.isArray(result?.items) ? result.items.map(mapLead) : [],
      totalCount: result?.totalCount ?? 0,
      page: result?.page ?? page,
      pageSize: result?.pageSize ?? pageSize,
      totalPages: result?.totalPages ?? 0,
      hasNextPage: result?.hasNextPage ?? false,
      hasPreviousPage: result?.hasPreviousPage ?? false,
    };
  }

  await delay(300);
  ensureDemoPersonContacts();
  const filtered = applyMockLeadFilters(leadStore.list(), params);
  const totalCount = filtered.length;
  const totalPages = Math.ceil(totalCount / pageSize) || 0;
  const startIndex = (page - 1) * pageSize;
  const items = filtered.slice(startIndex, startIndex + pageSize);

  return {
    items,
    totalCount,
    page,
    pageSize,
    totalPages,
    hasNextPage: page < totalPages,
    hasPreviousPage: page > 1,
  };
}

/** Aggregate lead statistics for the current organization. */
export async function getLeadStats(req?: RequestOptions): Promise<LeadStats> {
  if (!servesDemoData()) {
    const s = await authFetchJson<{
      total: number;
      converted: number;
      active: number;
      newLeads: number;
      contacted: number;
      qualified: number;
      conversionRate: number;
      thisWeek: number;
      hotLeads: number;
    }>('/api/leads/stats', req);
    return {
      total: s?.total ?? 0,
      converted: s?.converted ?? 0,
      active: s?.active ?? 0,
      newLeads: s?.newLeads ?? 0,
      contacted: s?.contacted ?? 0,
      qualified: s?.qualified ?? 0,
      conversionRate: s?.conversionRate ?? 0,
      thisWeek: s?.thisWeek ?? 0,
      hotLeads: s?.hotLeads ?? 0,
    };
  }
  await delay(150);
  const leads = leadStore.list();
  const total = leads.length;
  const converted = leads.filter((l) => l.isConverted).length;
  const active = total - converted;
  const newLeads = leads.filter((l) => l.status === 'New').length;
  const contacted = leads.filter(
    (l) => l.status === 'Contacted' || l.status === 'Attempted Contact' || l.status === 'Connected',
  ).length;
  // "Qualified or beyond", from the one shared definition. Mirrors the same count
  // in LeadRepository.GetStatsAsync; keep the two in step.
  const qualified = leads.filter((l) => statusIn(l.status, QUALIFIED_OR_BEYOND)).length;
  const oneWeekAgo = Date.now() - 7 * 24 * 60 * 60 * 1000;
  const thisWeek = leads.filter((l) => l.createdAtUtc && Date.parse(l.createdAtUtc) >= oneWeekAgo).length;
  const hotLeads = leads.filter((l) => (l.leadScore ?? 0) >= 70 && !l.isConverted).length;
  return {
    total,
    converted,
    active,
    newLeads,
    contacted,
    qualified,
    conversionRate: total > 0 ? Math.round((converted / total) * 100) : 0,
    thisWeek,
    hotLeads,
  };
}

/** Get a single lead by id. */
export async function getLeadById(id: string): Promise<Lead | null> {
  if (!servesDemoData()) {
    const lead = await authFetchJson<LeadRaw>(`/api/leads/${id}`);
    return lead ? mapLead(lead) : null;
  }
  await delay(150);
  return leadStore.list().find((l) => l.id === id) ?? null;
}

/** Get all leads (real API or mock) - non-paginated for export and legacy callers. */
export async function getLeads(req?: RequestOptions): Promise<Lead[]> {
  if (!servesDemoData()) {
    const list = await authFetchJson<LeadRaw[]>('/api/leads/all', req);
    return Array.isArray(list) ? list.map(mapLead) : [];
  }
  await delay(300);
  ensureDemoPersonContacts();
  return leadStore.list();
}

/** Search leads by name or email (non-paginated, for backward compatibility). */
export async function searchLeads(query: string): Promise<Lead[]> {
  if (!servesDemoData()) {
    const q = query?.trim() ? encodeURIComponent(query.trim()) : '';
    const list = await authFetchJson<LeadRaw[]>(`/api/leads/search?q=${q}`);
    return Array.isArray(list) ? list.map(mapLead) : [];
  }
  await delay(200);
  const leads = await getLeads();
  const q = query.trim().toLowerCase();
  if (!q) return leads;
  return leads.filter((l) => l.name.toLowerCase().includes(q) || l.email.toLowerCase().includes(q));
}

/** What an establishment adds to a lead, and the person fields any lead may carry. Sent as null on an update, a field is taken off. */
export interface LeadProfileFields {
  /**
   * The language to write to them in ("fr", "en", "de"). Left out: kept (a new lead follows
   * the workspace's); null or empty on an update takes it off, and they follow it again.
   */
  language?: string | null;
  jobTitle?: string | null;
  country?: string | null;
  establishmentType?: string | null;
  addressLine?: string | null;
  postalCode?: string | null;
  city?: string | null;
  website?: string | null;
  seats?: number | null;
  contactPersonName?: string | null;
  contactPersonRole?: string | null;
  contactPersonEmail?: string | null;
  contactPersonPhone?: string | null;
}

/** The profile fields as a demo record keeps them: absent rather than null. */
function demoProfile(params: LeadProfileFields): Partial<Lead> {
  const out: Partial<Lead> = {};
  for (const [key, value] of Object.entries(params) as [keyof LeadProfileFields, unknown][]) {
    if (value === null || value === undefined || value === '') continue;
    (out as Record<string, unknown>)[key] = value;
  }
  return out;
}

/** Create a lead. */
export async function createLead(params: LeadProfileFields & {
  /** A person (the default) or an establishment. A workspace that does not use the kind refuses it. */
  kind?: LeadKind;
  name: string;
  /** May be empty for an establishment. */
  email: string;
  phone?: string;
  companyId?: string;
  source?: string;
  status?: string;
  leadSourceId?: string;
  leadStatusId?: string;
  leadScore?: number;
  lastContactedAt?: string;
  description?: string;
  lifecycleStage?: string;
  /** The contact who referred this lead. */
  referredByContactId?: string;
  /** Create it even though an open lead already has this email. */
  allowDuplicate?: boolean;
  /**
   * 'import' for a row from a spreadsheet of people the workspace already knows:
   * the server then runs no lead.created automations, sends no webhook and starts
   * no first-response clock for it.
   */
  origin?: 'import';
  /** With origin 'import': run the lead.created automations anyway. */
  runAutomations?: boolean;
}): Promise<Lead | null> {
  if (!servesDemoData()) {
    const lead = await authFetchJson<LeadRaw>('/api/leads', {
      method: 'POST',
      body: JSON.stringify(params),
    });
    return lead ? mapLead(lead) : null;
  }
  await delay(200);
  const created: Lead = {
    id: mockId('lead'),
    kind: params.kind ?? 'person',
    name: params.name,
    email: params.email,
    phone: params.phone,
    language: params.language || undefined,
    ...demoProfile(params),
    companyId: params.companyId,
    source: params.source,
    status: params.status ?? 'New',
    leadSourceId: params.leadSourceId,
    leadStatusId: params.leadStatusId,
    leadScore: params.leadScore,
    lastContactedAt: params.lastContactedAt,
    description: params.description,
    lifecycleStage: params.lifecycleStage,
    isConverted: false,
    convertedAtUtc: undefined,
    createdAtUtc: new Date().toISOString(),
    ...(params.referredByContactId ? await demoReferrer(params.referredByContactId) : {}),
  };
  const saved = leadStore.add(created);
  ensureDemoPersonContacts();
  return saved;
}

/**
 * Update a lead. A field left out is kept; the phone, company, description and lifecycle
 * stage are taken off when sent as null. `version` is the lead as the edit read it: with
 * it, a save made after someone else saved the lead is refused (409, see
 * lib/editConflict.ts). The edit dialogs send it; a change to one field, or a pipeline
 * step, does not.
 */
export async function updateLead(
  id: string,
  params: LeadProfileFields & Partial<{
    kind: LeadKind;
    name: string;
    email: string;
    phone: string | null;
    companyId: string | null;
    source: string;
    status: string;
    leadSourceId: string;
    leadStatusId: string;
    leadScore: number;
    lastContactedAt: string;
    description: string | null;
    lifecycleStage: string | null;
    version: string;
    /** The steps to change, which the server merges into the stored pipeline (a step sent as null is taken off). See pipelinePatch. */
    pipelineState: string;
  }>,
): Promise<Lead | null> {
  if (!servesDemoData()) {
    const lead = await authFetchJson<LeadRaw>(`/api/leads/${id}`, {
      method: 'PUT',
      body: JSON.stringify(params),
    });
    return lead ? mapLead(lead) : null;
  }
  await delay(200);
  // Merged as the server merges it: what is sent is the change, not the pipeline.
  const changes = params.pipelineState === undefined ? params : {
    ...params,
    pipelineState: params.pipelineState
      ? applyPipelinePatch(leadStore.byId(id)?.pipelineState, params.pipelineState)
      : undefined,
  };
  const updated = leadStore.update(id, demoPatch<Lead>(changes));
  ensureDemoPersonContacts();
  return updated;
}

/**
 * Assign (or unassign) a lead's owner. Persisted server-side so every member of
 * the organization sees the same assignment — pass null to clear it. Falls back
 * to the local mock store in demo mode (no backend configured).
 */
export async function assignLead(id: string, assignedToUserId: string | null): Promise<Lead | null> {
  if (!servesDemoData()) {
    const lead = await authFetchJson<LeadRaw>(`/api/leads/${id}/assign`, {
      method: 'PUT',
      body: JSON.stringify({ assignedToUserId }),
    });
    return lead ? mapLead(lead) : null;
  }
  await delay(200);
  return leadStore.update(id, { assignedToId: assignedToUserId ?? undefined } as Partial<Lead>);
}

/** The referrer's id and name for a demo lead, read from the demo contacts. */
async function demoReferrer(contactId: string | null): Promise<Pick<Lead, 'referredByContactId' | 'referredByContactName'>> {
  if (!contactId) return { referredByContactId: undefined, referredByContactName: undefined };
  const contact = (await getContacts()).find((c) => c.id === contactId);
  return { referredByContactId: contactId, referredByContactName: contact?.name };
}

/**
 * Record who referred a lead, or clear it with null. Saved on the lead for the whole
 * workspace, so a teammate sees the same referrer. Allowed on a converted lead too.
 */
export async function setLeadReferral(id: string, contactId: string | null): Promise<Lead | null> {
  if (!servesDemoData()) {
    const lead = await authFetchJson<LeadRaw>(`/api/leads/${id}/referral`, {
      method: 'PUT',
      body: JSON.stringify({ contactId }),
    });
    return lead ? mapLead(lead) : null;
  }
  await delay(150);
  return leadStore.update(id, await demoReferrer(contactId));
}

/** Leads a contact referred, newest first. */
export async function getLeadsReferredBy(contactId: string): Promise<Lead[]> {
  if (!servesDemoData()) {
    const list = await authFetchJson<LeadRaw[]>(`/api/contacts/${contactId}/referred-leads`);
    return Array.isArray(list) ? list.map(mapLead) : [];
  }
  await delay(150);
  return leadStore
    .list()
    .filter((lead) => lead.referredByContactId === contactId)
    .sort((a, b) => (b.createdAtUtc ?? '').localeCompare(a.createdAtUtc ?? ''));
}

/** Delete a lead. */
export async function deleteLead(id: string): Promise<boolean> {
  if (!servesDemoData()) {
    const res = await authFetch(`/api/leads/${id}`, { method: 'DELETE' });
    return res.status === 204;
  }
  await delay(200);
  return leadStore.remove(id);
}

/** Convert a lead to company/contact/deal (create or attach existing). */
export interface ConvertLeadRequest {
  createContact: boolean;
  createDeal: boolean;
  dealName?: string;
  /** The new deal's amount, to the cent. */
  dealAmount?: number;
  /** As text, for servers from before amounts were numbers: plain digits only. */
  dealValue?: string;
  /** ISO code; left out, the deal is priced in the workspace's currency. */
  dealCurrency?: string;
  dealStage?: string;
  pipelineId?: string;
  dealStageId?: string;
  createNewCompany?: boolean;
  newCompanyName?: string;
  existingCompanyId?: string;
  existingContactId?: string;
  existingDealId?: string;
}

export interface ConvertLeadResult {
  companyId?: string | null;
  contactId?: string | null;
  dealId?: string | null;
}

export async function convertLead(leadId: string, request: ConvertLeadRequest): Promise<ConvertLeadResult | null> {
  if (!servesDemoData()) {
    const result = await authFetchJson<{
      companyId?: string | null;
      contactId?: string | null;
      dealId?: string | null;
    }>(`/api/leads/${leadId}/convert`, {
      method: 'POST',
      body: JSON.stringify(request),
    });
    return result
      ? { companyId: result.companyId ?? null, contactId: result.contactId ?? null, dealId: result.dealId ?? null }
      : null;
  }
  await delay(200);
  return null;
}

/**
 * Undo a lead's conversion: it is an open lead again, and can be edited and converted
 * again. Nothing is deleted. The contact and the deal it became stay; the lead keeps its
 * contact and no longer points at the deal. Throws an ApiError with code
 * "Lead.NotConverted" (409) when the lead is not converted, or no longer is.
 */
export async function unconvertLead(leadId: string): Promise<Lead | null> {
  if (!servesDemoData()) {
    const lead = await authFetchJson<LeadRaw>(`/api/leads/${leadId}/unconvert`, { method: 'POST' });
    return lead ? mapLead(lead) : null;
  }
  await delay(200);
  return leadStore.update(leadId, { isConverted: false, convertedAtUtc: undefined, convertedToDealId: undefined });
}
