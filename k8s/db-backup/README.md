# PostgreSQL Backup Controller — Quick Start

## 1. Prerequisites

- Docker Desktop with Kubernetes enabled (1.27+), `kubectl` and Helm.
- Identity PostgreSQL already deployed in `identity-ns`.
- StorageClass `standard` available (or adjust the PVC manifest).

Run all PowerShell commands from the repository root. Set the database credentials locally in `k8s/db-backup/database-backup-db-secret.yaml` before proceeding. Do not commit real passwords.

## 2. Create backup resources

```powershell
kubectl create namespace demo --dry-run=client -o yaml | kubectl apply -f -
kubectl apply -f .\k8s\db-backup\databasebackup-crd.yaml
kubectl wait --for=condition=Established crd/databasebackups.backup.example.com --timeout=60s
kubectl apply -f .\k8s\db-backup\database-backup-db-secret.yaml
kubectl apply -f .\k8s\db-backup\database-backup-db-pvc.yaml
kubectl apply -f .\k8s\db-backup\database-backup.yaml
kubectl apply -f .\k8s\db-backup\database-backup-sa.yaml
kubectl apply -f .\k8s\db-backup\database-backup-r.yaml
kubectl apply -f .\k8s\db-backup\database-backup-rb.yaml
```

Do not apply the entire directory: it contains an intentionally invalid manifest.

## 3. Build and deploy the controller

```powershell
docker build -f .\src\Guildly.Identity.Database.Backup.Controller\Dockerfile -t guildly-identity-backup-controller:lab5 .
kubectl apply -f .\k8s\db-backup\database-backup-deployment.yaml
kubectl rollout status deployment/databasebackup-controller -n demo --timeout=120s
kubectl get databasebackup,cronjob -n demo
```

The `identity-db-backup` CronJob should appear automatically. The image must be available to the Kubernetes runtime.

## 4. Run a manual backup

Before running the backup, insert a control record into `guildly_identity_db` using DBeaver and commit the transaction:

```sql
CREATE TABLE IF NOT EXISTS public.lab5_backup_probe (
    id integer PRIMARY KEY,
    marker text NOT NULL
);
INSERT INTO public.lab5_backup_probe (id, marker)
VALUES (1, 'guildly-lab5-backup-test')
ON CONFLICT (id) DO UPDATE SET marker = EXCLUDED.marker;
```

```powershell
kubectl create job backup-manual --from=cronjob/identity-db-backup -n demo
kubectl wait --for=condition=complete job/backup-manual -n demo --timeout=120s
kubectl logs job/backup-manual -n demo | Tee-Object -FilePath .\backup-manual.log
```

## 5. Restore the backup

```powershell
kubectl apply -f .\k8s\db-backup\database-backup-restore-pod.yaml
kubectl wait --for=condition=Ready pod/backup-restore-client -n demo --timeout=120s
kubectl exec -it backup-restore-client -n demo -- /bin/sh
```

Inside the Pod, replace the placeholder with the actual archive filename from the Job logs:

```sh
ls -lh /backups
DUMP="/backups/<archive-filename>.dump"
pg_restore --list "$DUMP"
RESTORE_DB="guildly_identity_restore_$(date -u +%Y%m%d%H%M%S)"
createdb --maintenance-db="$PGDATABASE" -T template0 "$RESTORE_DB" && \
pg_restore --exit-on-error --no-owner --no-privileges -d "$RESTORE_DB" "$DUMP" && \
psql -d "$RESTORE_DB" -v ON_ERROR_STOP=1 -c 'SELECT current_database(), id, marker FROM public.lab5_backup_probe;'
exit
```

The database user must have permission to create a database. The restored record should match the source record. The original database is not overwritten.

Remove the temporary Pod after verification:

```powershell
kubectl delete pod backup-restore-client -n demo
```
