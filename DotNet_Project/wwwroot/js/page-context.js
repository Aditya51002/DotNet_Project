(() => {
    const ROUTE_MAP = [
        { match: /^\/Child\/Journal/i, routeKey: 'journal', feature: 'Journal', availableActions: ['journal.draft', 'journal.submit', 'journal.get_entries'] },
        { match: /^\/Child\/Mood/i, routeKey: 'mood', feature: 'Mood', availableActions: ['mood.record', 'mood.get_today'] },
        { match: /^\/Child\/Insights/i, routeKey: 'child_insights', feature: 'Insights', availableActions: ['insights.get_child_summary'] },
        { match: /^\/Child\/Relaxation/i, routeKey: 'relaxation', feature: 'Relaxation', availableActions: ['breathing.start', 'game.start'] },
        { match: /^\/Child/i, routeKey: 'child_dashboard', feature: 'ChildDashboard', availableActions: ['mood.record', 'journal.draft', 'breathing.start', 'game.start', 'navigation.open_page'] },
        { match: /^\/Assessment/i, routeKey: 'assessment', feature: 'Assessment', availableActions: ['assessment.start', 'assessment.get_history'] },
        { match: /^\/Parent\/WeeklyInsights/i, routeKey: 'parent_weekly_insights', feature: 'WeeklyInsights', availableActions: ['insights.get_weekly', 'reports.get_latest'] },
        { match: /^\/Parent\/DailySummary/i, routeKey: 'parent_daily_summary', feature: 'DailySummary', availableActions: ['insights.get_daily_summary'] },
        { match: /^\/Parent\/Report/i, routeKey: 'parent_report', feature: 'Reports', availableActions: ['reports.get_latest'] },
        { match: /^\/Parent/i, routeKey: 'parent_dashboard', feature: 'ParentDashboard', availableActions: ['parent.get_linked_children', 'parent.get_child_summary', 'insights.get_weekly', 'reports.get_latest'] }
    ];

    const SENSITIVE_KEY_RE = /(password|token|secret|antiforgery|csrf|key|credential)/i;

    const resolveRouteMeta = (pathname) => {
        for (const entry of ROUTE_MAP) {
            if (entry.match.test(pathname)) return entry;
        }
        return { routeKey: 'home', feature: 'Home', availableActions: ['navigation.open_page', 'profile.get_current'] };
    };

    const collectSafeFormContext = (routeKey) => {
        const fields = [];
        const unsavedValues = {};
        const isParentPage = routeKey.startsWith('parent');

        const inputs = document.querySelectorAll('main input:not([type="hidden"]):not([type="password"]):not([type="submit"]), main textarea, main select');
        for (const el of inputs) {
            const name = (el.getAttribute('name') || el.id || '').trim();
            if (!name || SENSITIVE_KEY_RE.test(name)) continue;
            if (isParentPage && /journal/i.test(name)) continue;

            const labelEl = el.id ? document.querySelector(`label[for="${CSS.escape(el.id)}"]`) : null;
            const label = (labelEl?.textContent || el.getAttribute('placeholder') || name).trim().slice(0, 60);
            const type = el.tagName === 'SELECT' ? 'enum' : (el.tagName === 'TEXTAREA' ? 'text' : (el.type || 'text'));

            if (fields.length < 10) {
                fields.push({ name, type, label });
            }

            const val = (el.value || '').trim();
            if (val && Object.keys(unsavedValues).length < 10) {
                unsavedValues[name] = val.slice(0, 300);
            }
        }

        const selectedChildEl = document.querySelector('[data-selected-child-id], select[name="childProfileId"]');
        const selectedRecordId = selectedChildEl?.dataset?.selectedChildId || selectedChildEl?.value || null;
        return { fields, unsavedValues, selectedRecordId };
    };

    const getContext = () => {
        const meta = resolveRouteMeta(window.location.pathname || '/');
        const formCtx = collectSafeFormContext(meta.routeKey);
        return {
            routeKey: meta.routeKey,
            pageTitle: (document.title || '').slice(0, 100),
            feature: meta.feature,
            availableActions: meta.availableActions,
            fields: formCtx.fields,
            selectedRecordId: formCtx.selectedRecordId,
            unsavedValues: formCtx.unsavedValues
        };
    };

    window.MindCarePageContext = { getContext };
})();
