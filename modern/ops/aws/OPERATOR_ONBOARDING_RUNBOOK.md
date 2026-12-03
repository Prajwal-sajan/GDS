# Operator Onboarding Runbook

Tenants and the first owner are created with the existing CLI verbs (`tenant-create`, `invite-user`), run as a one-off ECS task using the migrate task definition with a command override. There are no public sign-up endpoints.

## Steps
1. Collect the operator's legal name, short code, admin email and phone, GST details, and fleet size. Get commercial approval.
2. Create the tenant:
   ```
   aws ecs run-task --cluster journeyos-<env> --task-definition journeyos-<env>-migrate \
     --launch-type FARGATE --network-configuration '<private subnets + app SG>' \
     --overrides '{"containerOverrides":[{"name":"migrate","command":["tenant-create","<CODE>","<Name>","<operatorId>","<ownerPhone>","<ownerName>"]}]}'
   ```
   The task log prints the owner's one-time invite code and its expiry. Send it to the owner over a separate channel.
3. Re-issue an expired invite: the same command with `["invite-user","<CODE>","<ownerPhone>"]`.
4. The owner signs in → "Activate with invite code", then configures:
   - routes, schedules and seat layouts;
   - fares;
   - staff and roles;
   - vehicles.
5. Partner channels (RedBus/OTA) and WhatsApp/SMS stay disabled until that operator's credentials are provided and tested in staging.
6. Run the acceptance script: a test booking, a cancel, and a report export in the operator's tenant.
7. Hand over the support contacts and the escalation path.

## Offboarding
Suspend with `["tenant-suspend","<CODE>","<reason>"]` (revokes sessions); `tenant-resume` restores access. Export data on request. Do not delete tenant data without written instruction and a retention check.
