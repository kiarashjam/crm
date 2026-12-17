// When a lead may become a customer. A club makes a customer only of someone who has
// signed and paid, so it turns this on: a lead then converts once its signature and its
// deposit are recorded, each with its date. A sales team that converts on a handshake
// leaves it off, the default, and converts as it always has. It belongs to the workspace,
// like what its leads are: whoever manages its settings sets it, and the server is the one
// that refuses a conversion (LeadService.ConvertAsync).

import { useEffect, useState } from 'react';
import { ArrowRightCircle, Loader2 } from 'lucide-react';
import { toast } from 'sonner';
import { useOrgOptional } from '@/app/contexts/OrgContext';
import { orgCan, PERMISSION, updateOrganizationSettings } from '@/app/api/organizations';
import { servesDemoData } from '@/app/api/apiClient';
import { useModules } from '@/app/hooks/useModules';
import { Button } from '@/app/components/ui/button';
import { Switch } from '@/app/components/ui/switch';
import { useT } from '@/app/i18n';

export function ConvertRuleCard() {
  const { t } = useT();
  // Optional: the settings page has the workspace, and a test or preview without one shows nothing.
  const orgContext = useOrgOptional();
  const currentOrg = orgContext?.currentOrg ?? null;
  const saved = currentOrg?.convertNeedsDeposit === true;
  const [value, setValue] = useState(saved);
  const [saving, setSaving] = useState(false);
  const orgId = currentOrg?.id;
  useEffect(() => setValue(saved), [orgId, saved]);
  const salesOn = useModules().sales;

  // Demo workspaces have no server to keep it or to refuse a conversion. Leads are the
  // Sales module's, so a workspace that has turned Sales off has none to convert.
  if (!currentOrg || servesDemoData() || !salesOn) return null;
  const canEdit = orgCan(currentOrg, PERMISSION.ManageSettings);

  const save = async () => {
    setSaving(true);
    try {
      await updateOrganizationSettings(currentOrg.id, { convertNeedsDeposit: value });
      await orgContext?.refreshOrgs();
      toast.success(t('leadConversion.rule.saved'));
    } catch (err) {
      // The server's own words are English only; the reason is logged for us.
      console.error(err);
      toast.error(t('leadConversion.rule.notSaved'));
    } finally {
      setSaving(false);
    }
  };

  return (
    <section aria-labelledby="convert-rule-settings" className="pt-6 border-t border-slate-200">
      <h3 id="convert-rule-settings" className="font-semibold text-slate-900 mb-1 flex items-center gap-2">
        <ArrowRightCircle className="w-4 h-4" aria-hidden />
        {t('leadConversion.rule.title')}
      </h3>
      <p className="text-sm text-slate-600 mb-4">{t('leadConversion.rule.intro')}</p>
      <div className="flex items-start gap-3 rounded-xl border border-slate-200 bg-white p-4">
        <Switch
          id="convert-rule-switch"
          checked={value}
          onCheckedChange={setValue}
          disabled={!canEdit || saving}
          aria-describedby="convert-rule-state"
        />
        <div className="min-w-0">
          <label htmlFor="convert-rule-switch" className="block font-medium text-slate-900">
            {t('leadConversion.rule.switch')}
          </label>
          <p id="convert-rule-state" className="mt-0.5 text-sm text-slate-600">
            {t(value ? 'leadConversion.rule.on' : 'leadConversion.rule.off')}
          </p>
        </div>
      </div>
      {canEdit ? (
        <div className="mt-4 flex justify-end">
          <Button type="button" onClick={() => void save()} disabled={saving || value === saved}>
            {saving && <Loader2 className="h-4 w-4 animate-spin" />}
            {t('leadConversion.rule.save')}
          </Button>
        </div>
      ) : (
        <p className="mt-3 text-xs text-slate-500">{t('leadConversion.rule.needsPermission')}</p>
      )}
    </section>
  );
}
