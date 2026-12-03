# AWS Architecture Diagram — JourneyOS GDS

```mermaid
flowchart LR
  subgraph Users
    U[Operator staff / agents<br/>browser]
    OTA[RedBus & OTA partners]
  end
  subgraph Edge["Global edge"]
    CF[CloudFront<br/>HTTPS · security headers<br/>*.cloudfront.net or custom domain]
    WAFE[WAF edge ACL<br/>AWS common rules<br/>non-prod IP allow-list]
  end
  subgraph Region["ap-south-1 Mumbai"]
    S3W[(S3 web bucket<br/>private · OAC · versioned<br/>releases/&lt;sha&gt; → current)]
    subgraph VPC["VPC 10.40.0.0/16 · 3 AZ"]
      subgraph Public["public subnets"]
        ALB[ALB<br/>CloudFront prefix list only<br/>X-Origin-Verify required]
        NAT[NAT gateway<br/>1 staging · 3 prod]
      end
      subgraph App["private app subnets"]
        API[ECS Fargate: api<br/>2..6 tasks]
        WRK[ECS Fargate: worker<br/>outbox · hold expiry · route blocks]
        MIG[ECS task: migrate<br/>one-off, owner creds]
      end
      subgraph Data["isolated data subnets (no internet route)"]
        RDS[(RDS PostgreSQL 17<br/>AUTHORITATIVE<br/>Multi-AZ in prod · PITR)]
        RED[(ElastiCache Redis<br/>cache + SignalR backplane<br/>NON-authoritative)]
      end
    end
    WAFR[WAF regional ACL]
    SM[Secrets Manager]
    KMS[KMS CMK]
    CW[CloudWatch logs · metrics · alarms]
    BK[AWS Backup vault]
    ECR[(ECR journeyos-api<br/>immutable · scan on push)]
    CT[CloudTrail → S3]
  end
  GH[GitHub Actions<br/>OIDC, no static keys]

  U --> CF
  OTA -->|/redbus/*| CF
  CF --- WAFE
  CF -->|static| S3W
  CF -->|/api /hubs /redbus /health| ALB
  ALB --- WAFR
  ALB --> API
  API --> RDS
  API --> RED
  WRK --> RDS
  WRK --> RED
  MIG --> RDS
  WRK -->|OTA callbacks, only if ExternalDelivery=Enabled| NAT
  API --> SM
  SM --- KMS
  RDS --- KMS
  API --> CW
  RDS --> BK
  GH -->|release role| ECR
  GH -->|deploy role| API
  GH -->|deploy role| S3W
  ECR --> API
```

Trust boundaries: internet ↔ CloudFront (TLS, WAF) · CloudFront ↔ ALB (prefix list + shared secret header, TLS with a custom domain) · app ↔ data (security-group-to-security-group only, TLS to RDS `VerifyFull` and Redis `ssl=true`).
