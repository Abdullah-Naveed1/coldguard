# Contribution Statement

| | |
|---|---|
| **Course** | DI-322 Web Technologies |
| **Project** | Project 2 - Storage Management with Weather Alerts (ColdGuard) |
| **Group** | 1 |

## Group Members

| No. | Name | Roll Number | Responsibility |
|:---:|---|:---:|---|
| 1 | Malaika Usman | BITF24M518 | Database design and security |
| 2 | Sadia Nadeem | BITF24M523 | Data access and stock management |
| 3 | Athar Mehmood | BITF24M510 | Weather data ingestion |
| 4 | Abdullah Naveed | BITF24M539 | Alert rule engine and alert lifecycle |
| 5 | Hafiz Muhammad Abdullah | BITF24M515 | Alert API, delivery and error handling |

## Work Done by Each Member

### 1. Malaika Usman (BITF24M518) - Database design and security

- Database schema, SQL migrations and migration runner
- Seed data and the ER diagram
- User accounts, login and JWT tokens
- Roles, endpoint policies and region / room level access
- Specification sections: data model, time zones

### 2. Sadia Nadeem (BITF24M523) - Data access and stock management

- Dapper repositories and the unit of work (`DbSession`)
- Locations, rooms, room requirements and products
- Stock movement ledger and stock checks (capacity, balance, product compatibility)
- Layer diagram
- Specification sections: scope, application architecture

### 3. Athar Mehmood (BITF24M510) - Weather data ingestion

- Scheduled weather job and the single-instance lock
- Open-Meteo client with timeout, retry and circuit breaker
- Weather simulator for testing and demonstration
- Health checks and the component diagram
- Specification sections: technology choices, provider failure, scale

### 4. Abdullah Naveed (BITF24M539) - Alert rule engine and alert lifecycle

- Room storage range and outside-weather limits
- Alert rules, severities and thresholds
- Alert storm control, forecast confirmation and automatic resolution
- Unit tests and the alert lifecycle diagram
- Specification sections: alerting rules, alert storms, forecast versus actual

### 5. Hafiz Muhammad Abdullah (BITF24M515) - Alert API, delivery and error handling

- Alert endpoints: list, filter, acknowledge, resolve
- Alert event feed, webhooks and alert audit trail
- Error handling, request validation and Swagger documentation
- README
- Specification sections: API overview, delivery, audit, risks

### Done together

- Specification: purpose, assumptions, design changes
- Final testing and demonstration

## Signatures

| No. | Name | Roll Number | Signature |
|:---:|---|:---:|---|
| 1 | Malaika Usman | BITF24M518 | |
| 2 | Sadia Nadeem | BITF24M523 | |
| 3 | Athar Mehmood | BITF24M510 | |
| 4 | Abdullah Naveed | BITF24M539 | |
| 5 | Hafiz Muhammad Abdullah | BITF24M515 | |
