# No Admin

**Alert** `NoAdmin`, critical: no one holds Breaking B's Admin role. This is also how to restore Admin access (IAM-06).

## What it means

Nobody can change settings, approve releases or manage access. Pricing and search continue. Signed-in users see a banner.

## Fix

Someone with at least the Cloud Application Administrator role in Microsoft Entra assigns the role:

1. Sign in to the [Microsoft Entra admin center](https://entra.microsoft.com).
2. Go to **Entra ID** > **Enterprise apps** > **All applications**, and open Breaking B's application.
3. Under **Manage**, select **Users and groups**, then **Add user/group**.
4. Select the user, then under **Select a role** choose **Admin**, and **Assign**.

The person signs out and in again. The alert resolves within a few minutes, when Breaking B next reads the assignments.

If the assignments cannot be read at all, Breaking B reports no count rather than zero, and this alert does not fire; the Roles screen says why. Usually the permission was never given: [let Breaking B list its role holders](../deployment/azure.md#let-breaking-b-list-its-role-holders).

## Related

- [Assign users and groups to an application](https://learn.microsoft.com/entra/identity/enterprise-apps/assign-user-or-group-access-portal) (Microsoft Learn)
- [Access control](../security/access-control.md)
- [Runbooks](README.md)
