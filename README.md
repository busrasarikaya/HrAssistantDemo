# Local HR Assistant with .NET and Local LLM

## Summary

This project demonstrates a local-first architecture for integrating a language model into a .NET application without relying on external APIs. It combines deterministic query handling with controlled LLM usage to achieve predictable, low-latency, and privacy-preserving behavior.

The system operates on structured HR data (CSV) and applies a retrieval-then-generation pattern where appropriate, while bypassing the model for queries that can be answered deterministically.

---

## Goals

- Eliminate dependency on external LLM APIs  
- Keep all data processing within a controlled environment  
- Minimize latency and operational cost  
- Avoid unnecessary LLM usage  
- Provide predictable and explainable behavior  

---

## Architecture

```
+----------------------+
|   Client (Blazor UI) |
+----------+-----------+
           |
           v
+----------------------+
|  HrChatService       |
|  (Orchestration)     |
+----------+-----------+
           |
           v
+----------------------+
| EmployeeRepository   |
| (CSV - In Memory)    |
+----------+-----------+
           |
           v
+----------------------+
|   Decision Layer     |
|----------------------|
| Deterministic Path   |
| LLM Path (Ollama)    |
+----------------------+
```

---

## Notes

- The LLM is treated as a stateless inference service  
- All business logic and authorization remain in the application layer  
- Communication with the model is performed over a local HTTP endpoint  

---

## Data Source

- Format: CSV  
- Loaded once at application startup  
- Stored in memory for fast access  

---

## Query Processing Pipeline

### 1. Query Parsing

User input is analyzed to extract intent and entities.

### 2. Retrieval

Structured retrieval instead of embeddings:
- Name matching  
- Field-based filtering  
- Lexical scoring  

### 3. Decision Layer

- Deterministic queries handled directly  
- Complex queries sent to LLM  

### 4. Context Construction

- Only relevant data injected  
- Context is constrained  

### 5. Response Generation

- LLM invoked via Ollama  
- No direct dataset access  

---

## Tech Stack

- .NET  
- ASP.NET Core / Blazor  
- Semantic Kernel  
- Ollama  
- CSV  

---

## Running the Project

```
ollama pull llama3.1:8b
ollama serve
dotnet run
```

---

## Author

Büşra Sarıkaya
