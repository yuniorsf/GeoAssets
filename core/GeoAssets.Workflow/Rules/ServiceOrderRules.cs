using GeoAssets.Workflow.Orders;

namespace GeoAssets.Workflow.Rules;

/// <summary>
/// Central authorization engine for service order actions.
///
/// <b>The organization gate comes first (XD01-332).</b> Before any rule is consulted,
/// <see cref="Evaluate"/> checks that the principal may reach the order at all: it belongs to
/// the order's organization, or its organization holds a cross-organization grant covering
/// the order, or the order was dispatched to it (see <see cref="OrderOrganizationGate"/>). A
/// principal that fails is denied with <see cref="RuleDenialCode.OutsideOrganization"/>
/// whatever its role; one that passes is granted nothing by passing — the chain below decides.
/// Creation has no order to gate; a host must only ever create an order under the creating
/// principal's own organization.
///
/// <b>Scoped-role grants (XD01-326).</b> A principal that reaches the order only through grants
/// with <see cref="WorkflowOrgGrant.RequiresScopedRole"/> is decided by the roles it holds on the
/// order's organization, never by its home roles: the action must be one such a grant lists and
/// the principal holds there, and the chain below then sees it with only those roles and
/// permissions. Organization-wide grants are unchanged.
///
/// Then it evaluates a chain of <see cref="IServiceOrderRule"/> instances using deny-overrides logic:
///   • Any explicit DENY wins over all ALLOWs.
///   • At least one explicit ALLOW with no DENYs → granted.
///   • All rules abstain → denied by default (fail-closed).
///
/// Creation is gated by a separate chain of <see cref="IOrderCreationRule"/> instances
/// (no <see cref="IServiceOrder"/> exists yet at creation time), using the same
/// deny-overrides logic. Extend either chain via <see cref="AddRule"/> / <see cref="AddCreationRule"/>.
///
/// Passing an <see cref="Orders.OrderTypeRegistry"/> lets the engine also honor
/// per-order-type <see cref="OrderType.ActionPermissions"/>: when an order type defines
/// permissions for a given action, satisfying them is required and overrides the
/// built-in default rules for that action; when it defines none for that action,
/// evaluation falls through to the defaults unchanged.
///
/// Usage:
/// <code>
///   var rules = new ServiceOrderRules(orderTypeRegistry)
///       .AddRule(new MyCustomSupervisorRule())
///       .AddCreationRule(new MyCustomCreationRule());
///
///   bool canCreate = rules.CanCreate(principal, orderType);
///   var  result    = rules.Evaluate(principal, OrderAction.Approve, order);
/// </code>
/// </summary>
public sealed partial class ServiceOrderRules
{
    private readonly List<IServiceOrderRule>   _rules;
    private readonly List<IOrderCreationRule>  _creationRules;
    private readonly bool                      _allowOrdersWithoutOrganization;
    private readonly TimeProvider              _timeProvider;
    private readonly OrderTypeRegistry?        _orderTypeRegistry;

    /// <param name="orderTypeRegistry">
    /// Optional. When supplied, <see cref="Evaluate"/> also consults each order type's
    /// <see cref="OrderType.ActionPermissions"/> (see class summary). When omitted,
    /// evaluation only ever uses the built-in default rules — the same behavior as before
    /// this parameter existed.
    /// </param>
    /// <param name="roleGrants">
    /// Optional. Overrides <see cref="RoleBasedActionRule.DefaultRoleGrants"/> — which
    /// actions each role name grants — without needing to add a custom
    /// <see cref="IServiceOrderRule"/> or edit this class. Omit to keep the defaults.
    /// </param>
    /// <param name="unrestrictedRoles">
    /// Optional. Overrides <see cref="RoleBasedActionRule.DefaultUnrestrictedRoles"/> —
    /// role names granted every action. Omit to keep the default ("Administrator").
    /// </param>
    /// <param name="recipientRoleGrants">
    /// Optional. Actions a dispatch recipient (direct/group/org) may additionally perform
    /// when they also hold the paired role — see <see cref="DispatchRecipientRule"/>. Unlike
    /// <paramref name="roleGrants"/> (global, applies to every order), this only applies to
    /// orders actually dispatched to the principal. Omit to keep the default (none — a
    /// recipient without a configured role grant still only gets View/Annotate/Accept).
    /// </param>
    /// <param name="allowOrdersWithoutOrganization">
    /// What the organization gate does with an order that has no organization
    /// (<see cref="Guid.Empty"/>) — see <see cref="ServiceOrderRulesOptions.AllowOrdersWithoutOrganization"/>.
    /// True (the default) keeps such orders reachable as before the gate existed.
    /// </param>
    /// <param name="timeProvider">
    /// Clock a cross-organization grant's <see cref="WorkflowOrgGrant.ExpiresAt"/> is compared
    /// with; the system clock when omitted.
    /// </param>
    public ServiceOrderRules(
        OrderTypeRegistry? orderTypeRegistry = null,
        IReadOnlyDictionary<string, IReadOnlySet<OrderAction>>? roleGrants = null,
        IReadOnlySet<string>? unrestrictedRoles = null,
        IReadOnlyDictionary<string, IReadOnlySet<OrderAction>>? recipientRoleGrants = null,
        bool allowOrdersWithoutOrganization = true,
        TimeProvider? timeProvider = null)
    {
        _allowOrdersWithoutOrganization = allowOrdersWithoutOrganization;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _orderTypeRegistry = orderTypeRegistry;

        _rules =
        [
            new CreatorRule(orderTypeRegistry),
            new AssigneeRule(),
            new DispatchRecipientRule(recipientRoleGrants),
            new OrderTypeActionPermissionRule(orderTypeRegistry),
            new RoleBasedActionRule(roleGrants, unrestrictedRoles),
            new CrossOrgGrantRule(_timeProvider),
        ];

        _creationRules =
        [
            new CreationPolicyRule(),
        ];
    }

    // ── Fluent configuration ──────────────────────────────────────────────────

    /// <summary>Appends a custom rule to the action-evaluation chain.</summary>
    public ServiceOrderRules AddRule(IServiceOrderRule rule)
    {
        _rules.Add(rule);
        return this;
    }

    /// <summary>Appends a custom rule to the creation-evaluation chain.</summary>
    public ServiceOrderRules AddCreationRule(IOrderCreationRule rule)
    {
        _creationRules.Add(rule);
        return this;
    }

    // ── Creation gate ─────────────────────────────────────────────────────────

    /// <summary>
    /// Returns true if <paramref name="principal"/> is allowed to create an order
    /// of the given <paramref name="orderType"/>, using the same deny-overrides logic
    /// as <see cref="Evaluate"/> over the creation-rule chain (see <see cref="AddCreationRule"/>).
    /// The built-in <see cref="CreationPolicyRule"/> grants when the principal satisfies
    /// at least one of <see cref="OrderType.CreationPolicies"/> (or when none are defined),
    /// and otherwise abstains — leaving room for a custom creation rule to grant access
    /// through a different path entirely.
    /// </summary>
    public bool CanCreate(WorkflowPrincipal principal, OrderType orderType)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (string.IsNullOrEmpty(principal.UserId)) return false;

        bool anyAllow = false;
        foreach (var rule in _creationRules)
        {
            var verdict = rule.Evaluate(principal, orderType);
            if (verdict == false)
                return false;
            if (verdict == true)
                anyAllow = true;
        }

        return anyAllow;
    }

    // ── View gate ─────────────────────────────────────────────────────────────

    /// <summary>Returns true if the principal can view the order.</summary>
    public bool CanView(WorkflowPrincipal principal, IServiceOrder order)
        => Evaluate(principal, OrderAction.View, order).Allowed;

    // ── Generic action gate ───────────────────────────────────────────────────

    /// <summary>
    /// Evaluates whether <paramref name="principal"/> may perform
    /// <paramref name="action"/> on <paramref name="order"/>: the organization gate first
    /// (see the class summary), then the rule chain, held for a principal that reaches the order only
    /// through a dispatch to its type's <see cref="OrderType.RecipientAccess"/> (XD01-333, see
    /// <c>LimitToRecipientAccess</c>). <see cref="RuleEvaluationResult.Code"/> tells the refusals apart.
    /// </summary>
    public RuleEvaluationResult Evaluate(
        WorkflowPrincipal principal,
        OrderAction   action,
        IServiceOrder     order)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (string.IsNullOrEmpty(principal.UserId))
            return Anonymous(action);

        var context = new RuleEvaluationContext(principal, order, ResolveRelationship(principal, order));
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

        if (!OrderOrganizationGate.Passes(context, _allowOrdersWithoutOrganization, utcNow))
        {
            return RuleEvaluationResult.Deny(
                action, "The order is outside the principal's organization.", RuleDenialCode.OutsideOrganization);
        }

        return LimitToRecipientAccess(EvaluateAdmitted(action, context, utcNow), context);
    }

    /// <summary>
    /// Whether <paramref name="principal"/> passes the organization gate on
    /// <paramref name="order"/> — the first half of <see cref="Evaluate"/>, on its own. For a
    /// route that evaluates no rule (a plain read) and still must not reveal another
    /// organization's order. Passing grants nothing.
    /// </summary>
    public bool PassesOrganizationGate(WorkflowPrincipal principal, IServiceOrder order)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (string.IsNullOrEmpty(principal.UserId)) return false;

        var context = new RuleEvaluationContext(principal, order, ResolveRelationship(principal, order));
        return OrderOrganizationGate.Passes(context, _allowOrdersWithoutOrganization, _timeProvider.GetUtcNow().UtcDateTime);
    }

    /// <summary>
    /// The rule chain alone, without the organization gate — exactly what <see cref="Evaluate"/>
    /// did before the gate existed. Not an authorization entry point: it exists so a test can
    /// prove the gate changes no outcome for a principal that passes it, and is internal so no
    /// host or request can reach it.
    /// </summary>
    internal RuleEvaluationResult EvaluateRuleChainOnly(
        WorkflowPrincipal principal,
        OrderAction   action,
        IServiceOrder     order)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (string.IsNullOrEmpty(principal.UserId))
            return Anonymous(action);

        return EvaluateChain(action, new RuleEvaluationContext(principal, order, ResolveRelationship(principal, order)));
    }

    private static RuleEvaluationResult Anonymous(OrderAction action) =>
        RuleEvaluationResult.Deny(action, "Anonymous users cannot act on orders.", RuleDenialCode.Anonymous);

    private RuleEvaluationResult EvaluateChain(OrderAction action, RuleEvaluationContext context)
    {
        bool anyAllow = false;
        foreach (var rule in _rules)
        {
            var verdict = rule.Evaluate(action, context);
            if (verdict == false)
                return RuleEvaluationResult.Deny(action, $"Denied by rule '{rule.Name}'.", RuleDenialCode.DeniedByRule);
            if (verdict == true)
                anyAllow = true;
        }

        return anyAllow
            ? RuleEvaluationResult.Allow(action, "Allowed by evaluation chain.")
            : RuleEvaluationResult.Deny(action, "No rule granted this action.", RuleDenialCode.NoRuleGranted);
    }

    // ── Relationship resolver ─────────────────────────────────────────────────

    /// <summary>
    /// Computes the flags describing how the principal relates to the order.
    /// All flags that apply are OR-ed together.
    /// </summary>
    public static OrderUserRelationship ResolveRelationship(
        WorkflowPrincipal principal,
        IServiceOrder     order)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(order);

        var rel = OrderUserRelationship.None;

        if (string.Equals(order.CreatedBy, principal.UserId, StringComparison.Ordinal))
            rel |= OrderUserRelationship.Creator;

        if (string.Equals(order.AssignedTo, principal.UserId, StringComparison.Ordinal))
            rel |= OrderUserRelationship.Assignee;

        foreach (var dispatch in order.Dispatches)
        {
            switch (dispatch.TargetType)
            {
                case DispatchTargetType.User when string.Equals(dispatch.TargetId, principal.UserId, StringComparison.Ordinal):
                    rel |= OrderUserRelationship.DirectRecipient;
                    break;

                case DispatchTargetType.Group when principal.BelongsToGroup(dispatch.TargetId):
                    rel |= OrderUserRelationship.GroupMember;
                    break;

                case DispatchTargetType.Organization when principal.BelongsToOrganization(dispatch.TargetId):
                    rel |= OrderUserRelationship.OrgMember;
                    break;
            }

            if (string.Equals(dispatch.DispatchedBy, principal.UserId, StringComparison.Ordinal))
                rel |= OrderUserRelationship.Dispatcher;
        }

        return rel;
    }

    // ── Policy matcher ────────────────────────────────────────────────────────

    internal static bool SatisfiesPolicy(WorkflowPrincipal p, PolicyKind kind, string value) => kind switch
    {
        PolicyKind.Role         => p.HasRole(value),
        PolicyKind.Permission   => p.HasPermission(value),
        PolicyKind.Group        => p.BelongsToGroup(value),
        PolicyKind.Organization => p.BelongsToOrganization(value),
        _                       => false,
    };
}

// ── Default built-in rules ─────────────────────────────────────────────────────

/// <summary>
/// The creator of an order may always view it, annotate it, and cancel it while a
/// Cancel-triggering transition still exists from its current state (see
/// <see cref="ServiceOrderTransitions.HasTransitionFor"/> — for order types with no
/// custom workflow graph this is exactly "still Draft or Pending", the historical
/// behavior; for a custom graph it's derived from that type's own transitions).
/// </summary>
file sealed class CreatorRule(OrderTypeRegistry? orderTypeRegistry = null) : IServiceOrderRule
{
    public string Name => "CreatorRule";

    public bool? Evaluate(OrderAction action, RuleEvaluationContext ctx)
    {
        if (!ctx.Is(OrderUserRelationship.Creator)) return null;

        if (action == OrderAction.View || action == OrderAction.Annotate) return true;
        if (action != OrderAction.Cancel) return null;

        return ServiceOrderTransitions.HasTransitionFor(
                   orderTypeRegistry?.Find(ctx.Order.OrderTypeId), ctx.Order.Status, OrderAction.Cancel)
            ? true : null;
    }
}

/// <summary>
/// The user directly assigned to an order may view it, execute it, and complete it.
/// </summary>
file sealed class AssigneeRule : IServiceOrderRule
{
    public string Name => "AssigneeRule";

    public bool? Evaluate(OrderAction action, RuleEvaluationContext ctx)
    {
        if (!ctx.Is(OrderUserRelationship.Assignee)) return null;

        return action == OrderAction.View || action == OrderAction.Execute
            || action == OrderAction.Complete || action == OrderAction.Annotate
            ? true : null;
    }
}

/// <summary>
/// Users who are direct recipients of a dispatch, or members of a dispatched-to
/// group or organization, may unconditionally view, annotate, and accept the order —
/// "accept" being how any qualifying member of a dispatched-to group/org claims an
/// order that wasn't addressed to a pre-named individual.
///
/// Broader actions (<see cref="OrderAction.Assign"/>, <see cref="OrderAction.Dispatch"/>,
/// <see cref="OrderAction.Execute"/>, <see cref="OrderAction.Reject"/>, or any other
/// action a host chooses to configure) require *also* holding a paired role — set via
/// <paramref name="roleGrants"/> — expressing "(is a recipient of this dispatch) AND (has role X)."
/// This is deliberately narrower than <see cref="RoleBasedActionRule"/>'s global role grants:
/// a role listed here only unlocks the action on orders actually dispatched to the principal,
/// not on every order in the system.
/// </summary>
file sealed class DispatchRecipientRule(
    IReadOnlyDictionary<string, IReadOnlySet<OrderAction>>? roleGrants = null) : IServiceOrderRule
{
    public string Name => "DispatchRecipientRule";

    private readonly IReadOnlyDictionary<string, IReadOnlySet<OrderAction>> _roleGrants =
        roleGrants ?? new Dictionary<string, IReadOnlySet<OrderAction>>(StringComparer.Ordinal);

    public bool? Evaluate(OrderAction action, RuleEvaluationContext ctx)
    {
        if ((ctx.Relationship & OrderOrganizationGate.RecipientFlags) == OrderUserRelationship.None) return null;

        if (action == OrderAction.View || action == OrderAction.Annotate || action == OrderAction.Accept)
            return true;

        foreach (var (role, actions) in _roleGrants)
        {
            if (actions.Contains(action) && ctx.Principal.HasRole(role))
                return true;
        }

        return null;
    }
}

/// <summary>
/// Default role-based action grants. Mirrors common supervisory hierarchies, but the
/// mapping is data (not a hardcoded switch), so a host can narrow, extend, or replace
/// it entirely via the <c>roleGrants</c>/<c>unrestrictedRoles</c> parameters on
/// <see cref="ServiceOrderRules"/>'s constructor — without editing this class — e.g. to
/// stop granting Supervisors <see cref="OrderAction.Reject"/>, or to add a new tier.
///
/// Roles in <paramref name="unrestrictedRoles"/> (default: "Administrator") grant every
/// action. Every other entry in <paramref name="roleGrants"/> (default: "Supervisor" and
/// "OrderSupervisor" → View/Approve/Reject/Assign/Dispatch/Cancel/Annotate) grants only its listed actions.
/// A principal with no matching role abstains, same as every other built-in rule.
/// </summary>
file sealed class RoleBasedActionRule(
    IReadOnlyDictionary<string, IReadOnlySet<OrderAction>>? roleGrants = null,
    IReadOnlySet<string>? unrestrictedRoles = null) : IServiceOrderRule
{
    public static readonly IReadOnlyDictionary<string, IReadOnlySet<OrderAction>> DefaultRoleGrants =
        new Dictionary<string, IReadOnlySet<OrderAction>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Supervisor"] = new HashSet<OrderAction>
            {
                OrderAction.View, OrderAction.Approve, OrderAction.Reject,
                OrderAction.Assign, OrderAction.Dispatch, OrderAction.Cancel,
                OrderAction.Annotate,
            },
            // XD01-600: a Supervisor's order actions for a role that edits no features (the seeder gives it no features:edit).
            ["OrderSupervisor"] = new HashSet<OrderAction>
            {
                OrderAction.View, OrderAction.Approve, OrderAction.Reject,
                OrderAction.Assign, OrderAction.Dispatch, OrderAction.Cancel,
                OrderAction.Annotate,
            },
        };

    public static readonly IReadOnlySet<string> DefaultUnrestrictedRoles =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Administrator" };

    private readonly IReadOnlyDictionary<string, IReadOnlySet<OrderAction>> _roleGrants =
        roleGrants ?? DefaultRoleGrants;
    private readonly IReadOnlySet<string> _unrestrictedRoles =
        unrestrictedRoles ?? DefaultUnrestrictedRoles;

    public string Name => "RoleBasedActionRule";

    public bool? Evaluate(OrderAction action, RuleEvaluationContext ctx)
    {
        if (_unrestrictedRoles.Any(ctx.Principal.HasRole))
            return true;

        foreach (var (role, actions) in _roleGrants)
        {
            if (actions.Contains(action) && ctx.Principal.HasRole(role))
                return true;
        }

        return null;
    }
}

/// <summary>
/// Consults the current order's <see cref="OrderType.ActionPermissions"/> (resolved via
/// the optional <see cref="OrderTypeRegistry"/> passed to <see cref="ServiceOrderRules"/>).
///
/// When the order's type defines one or more permission entries for the action being
/// evaluated, satisfying at least one is required — returning <c>false</c> here overrides
/// any grant from the built-in default rules, since a single explicit DENY wins the whole
/// evaluation. When the type defines no entries for that action (or no registry was
/// supplied, or the type isn't registered), this rule abstains and evaluation falls
/// through to the defaults unchanged.
/// </summary>
file sealed class OrderTypeActionPermissionRule(OrderTypeRegistry? registry) : IServiceOrderRule
{
    public string Name => "OrderTypeActionPermissionRule";

    public bool? Evaluate(OrderAction action, RuleEvaluationContext ctx)
    {
        var orderType = registry?.Find(ctx.Order.OrderTypeId);
        if (orderType is null) return null;

        var permissions = orderType.ActionPermissions
            .Where(p => p.Action == action && (p.FromStateKey is null || string.Equals(p.FromStateKey, ctx.Order.Status, StringComparison.Ordinal)))
            .ToList();
        if (permissions.Count == 0) return null;

        return permissions.Any(p => ServiceOrderRules.SatisfiesPolicy(ctx.Principal, p.Kind, p.Value));
    }
}

// ── Default built-in creation rule ─────────────────────────────────────────────

/// <summary>
/// Grants creation when the principal satisfies at least one of
/// <see cref="OrderType.CreationPolicies"/> (any-match), or when none are defined
/// (creation is then open to all authenticated users). Abstains — rather than
/// explicitly denying — when policies are defined but unsatisfied, so a custom
/// <see cref="IOrderCreationRule"/> can still grant access through a different path.
/// </summary>
file sealed class CreationPolicyRule : IOrderCreationRule
{
    public string Name => "CreationPolicyRule";

    public bool? Evaluate(WorkflowPrincipal principal, OrderType orderType)
    {
        var policies = orderType.CreationPolicies;
        if (policies.Count == 0) return true;

        return policies.Any(p => ServiceOrderRules.SatisfiesPolicy(principal, p.Kind, p.Value))
            ? true
            : null;
    }
}
