# One check attempt. Rendered by deploy/checker/run-check.sh — do not apply by hand.
apiVersion: batch/v1
kind: Job
metadata:
  name: check-${ATTEMPT}
  namespace: crackhash-checker
  labels:
    crackhash.lab/student: ${STUDENT}
    crackhash.lab/attempt: "${ATTEMPT}"
spec:
  backoffLimit: 0                  # a failed check is a result, not something to retry blindly
  activeDeadlineSeconds: 9000      # hard stop: a stuck check never burns the grant overnight
  ttlSecondsAfterFinished: 604800  # Job and its log disappear after a week (the report stays in Object Storage)
  template:
    metadata:
      labels:
        crackhash.lab/role: checker-run
    spec:
      serviceAccountName: checker
      restartPolicy: Never
      securityContext:
        runAsNonRoot: true
        seccompProfile: { type: RuntimeDefault }
      containers:
        - name: checker
          image: ${CHECKER_IMAGE}
          imagePullPolicy: IfNotPresent
          args: [${ARGS}]
          envFrom:
            - secretRef: { name: checker-s3, optional: true }
            - configMapRef: { name: checker-config, optional: true }
          resources:
            requests: { cpu: 100m, memory: 192Mi }
            limits: { memory: 512Mi }
          securityContext:
            allowPrivilegeEscalation: false
            capabilities: { drop: ["ALL"] }
          volumeMounts:
            - { name: tmp, mountPath: /tmp }
${EXTRA_MOUNTS}
      volumes:
        - name: tmp
          emptyDir: { sizeLimit: 256Mi }
${EXTRA_VOLUMES}
