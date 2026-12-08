# Nodes may pull any image of the course registry, so without this policy a student could run (and inspect)
# another student's image. In every namespace that belongs to a student (lab-sNN and the checker's chk-*),
# pods may only use the student's own repositories, the course mirror and the official MongoDB/RabbitMQ images.
# ${REGISTRY_PREFIX} is substituted at deploy time (Terraform templatefile or sed), e.g. cr.yandex/crp123.
apiVersion: admissionregistration.k8s.io/v1
kind: ValidatingAdmissionPolicy
metadata:
  name: crackhash-student-images
spec:
  failurePolicy: Fail
  matchConstraints:
    namespaceSelector:
      matchExpressions:
        - { key: crackhash.lab/student, operator: Exists }
    resourceRules:
      - apiGroups: [""]
        apiVersions: ["v1"]
        operations: ["CREATE", "UPDATE"]
        resources: ["pods"]
  variables:
    - name: allowed
      expression: >-
        [
          '${REGISTRY_PREFIX}/' + namespaceObject.metadata.labels['crackhash.lab/student'] + '/',
          '${REGISTRY_PREFIX}/mirror/',
          'mongo:', 'rabbitmq:', 'docker.io/library/mongo:', 'docker.io/library/rabbitmq:'
        ]
    - name: images
      expression: >-
        object.spec.containers.map(c, c.image)
        + (has(object.spec.initContainers) ? object.spec.initContainers.map(c, c.image) : [])
  validations:
    - expression: "variables.images.all(i, variables.allowed.exists(p, i.startsWith(p)))"
      messageExpression: "'images must come from your own repositories or the course mirror: ' + variables.images.filter(i, !variables.allowed.exists(p, i.startsWith(p))).join(', ')"
---
apiVersion: admissionregistration.k8s.io/v1
kind: ValidatingAdmissionPolicyBinding
metadata:
  name: crackhash-student-images
spec:
  policyName: crackhash-student-images
  validationActions: ["Deny"]
