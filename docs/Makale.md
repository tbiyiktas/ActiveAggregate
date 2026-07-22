### **Aggregate Root’ları Actor’a Dönüştürmek: DDD ile Actor Model’in Platform Seviyesinde Sentezi**

**Versiyon:** 1.4  
**Durum:** Referans makale  
**Son güncelleme:** 2026-07-22  
**Not:** Önceki taslaklar `docs/archive/` altında tutulur. Bu dosya aktif/final referans metindir.

#### 1. Giriş

Domain-Driven Design (DDD), karmaşık iş yazılımlarında **consistency boundary** kavramını merkeze koyar. Aggregate ve Aggregate Root, bu sınırın temel yapı taşlarıdır. Ancak klasik DDD uygulamalarında Aggregate Root’ların **çalışma zamanı davranışı** genellikle yeterince tanımlanmaz. Eşzamanlı erişim, command sıralaması, tek sahiplik, idempotency ve distributed ownership gibi konular her bounded context tarafından yeniden çözülmek zorunda kalınır.

Bu makalede, Aggregate Root’lara **programlama ortamı tarafından örtük (implicit) Actor/Mailbox semantiği** sağlayan daha katı bir yaklaşımı savunuyoruz. Bu yaklaşım, DDD’nin Aggregate modelini Actor ve Virtual Actor paradigmalarıyla platform seviyesinde sentezleyerek, consistency ve concurrency sınırlarını aynı birim üzerinde hizalamayı hedefler.

Vaughn Vernon, InfoQ’da yayınladığı makalesinde bu uyumu şu şekilde ifade etmektedir:

> “The Actor model is well-suited for DDD; with messages representing concepts in the ubiquitous language and **using aggregates as actors**, a message can directly be sent to the aggregate where business rules are applied and entities persisted.”

Bu ifade, Aggregate Root’ların Actor olarak modellenmesinin yalnızca teknik bir tercih değil, domain davranışının doğal bir çalışma zamanı modeliyle desteklenmesi gerektiğini vurgular.

#### 2. Klasik DDD’de Aggregate Root ve Concurrency Sorunları

Klasik modelde Aggregate Root’lar genellikle repository + handler akışı ile işlenir. Bu modelin temel eksiklikleri şunlardır:

- Eşzamanlı Aggregate erişimi kontrolsüzdür.
- Command sıralaması garanti edilmez.
- Aggregate state’inin tek sahipliği tanımlı değildir.
- Optimistic concurrency, idempotency ve event publishing her seferinde yeniden çözülür.
- Distributed ortama geçişte activation, passivation ve ownership problemleri ortaya çıkar.

Bu sorunlar, özellikle yüksek eşzamanlılık gerektiren domain’lerde ciddi veri tutarsızlığı ve race condition riskleri yaratır.

#### 3. Çözüm: Aggregate Root’lara Örtük Actor Semantiği

Önerdiğimiz modelde her Aggregate Root, programlama ortamı tarafından **örtük olarak bir Actor/Mailbox** şeklinde çalıştırılır.

Temel eşitlikler:

| Aggregate Kavramı          | Actor Model Karşılığı       |
|---------------------------|-----------------------------|
| Aggregate Root            | Actor Identity              |
| Aggregate Object Graph    | Actor State                 |
| Aggregate Command         | Actor Message               |
| Domain Event              | Actor Output                |
| AggregateId               | Actor Address               |

Actor semantiği Aggregate sınıfının içine teknik altyapı olarak eklenmez. Runtime katmanı bu garantileri (serialized execution, single ownership, virtual lifecycle) sağlar. Domain modeli ise yalnızca iş kurallarına odaklanır.

#### 4. Temel Aksiyomlar

Model aşağıdaki 10 aksiyoma dayanır:

1. **Tek Sahiplik** — Her Aggregate state’inin tek mantıksal sahibi kendi Actor’üdür.
2. **Tek Giriş Noktası** — State değişikliği yalnızca mailbox’a gönderilen komutla başlar.
3. **Sıralı İşleme** — Bir Aggregate aynı anda yalnızca bir komut işler.
4. **Senkron ve Kapsüllenmiş İç Dünya** — Entity ve Value Object’ler senkron çalışır; mutation yalnızca Aggregate Root üzerinden yapılır.
5. **Kimlikle Referans** — Bir Aggregate başka Aggregate’in nesne referansını taşımaz.
6. **Atomik Mesaj** — State + Version + Outbox + Processed Message aynı transaction’da kaydedilir.
7. **At-least-once + Idempotency** — Aynı `MessageId` tekrar geldiğinde business effect tekrar uygulanmaz.
8. **Virtual Lifecycle** — Aggregate’ler lazy activate ve idle durumda passivate edilebilir.
9. **Dış I/O Yok** — Aggregate transaction’ı içinde uzak veya güvenilmez I/O çağrısı yapılmaz.
10. **Query Ayrımı** — Normal sorgular Aggregate Actor üzerinden yapılmaz (CQRS).

Bu aksiyomlar, Aggregate Root’un hem **consistency boundary** hem de **concurrency boundary** olmasını aynı anda sağlar.

#### 5. Gerçek Hayat Uygulaması: Sınav Çözme Sistemi (ExamAttempt)

Sınav çözme sistemi, bu modelin güçlü biçimde uyduğu bir domaindir.

Her başlatılan test denemesi bağımsız bir **ExamAttempt Actor** olur. Aynı adayın cevapları sıralı işlenirken, farklı adayların denemeleri yüksek paralellikle çalışabilir.

**Temel Tasarım Kararları:**
- `ExamAttempt` Aggregate Root ve Actor’dür.
- `AttemptQuestion` sade bir Entity’dir; mutation metotları `internal`’dır.
- Test başladığında **ExamFormSnapshot** üretilir (canlı `ExamDefinition`’dan decoupling).
- Zaman kontrolü runtime’ın ürettiği `AcceptedAtUtc` ile yapılır.
- Süre bitimi **durable reminder** ile otomatik olarak tetiklenir.
- Her komut `MessageId` taşır; idempotency garanti edilir.
- Normal sorgular read model (projection) üzerinden yapılır.

Bu yapı, binlerce adayın eşzamanlı test çözmesini güvenli ve ölçeklenebilir kılar.

#### 6. Literatür ve Endüstri Desteği

Aggregate Root’ların Actor olarak modellenmesi bilinen ve desteklenen bir yaklaşımdır.

Vaughn Vernon’un yukarıdaki alıntısı, Aggregate’leri Actor olarak kullanmanın DDD ile doğal bir uyum içinde olduğunu net bir şekilde ortaya koymaktadır. Akka Cluster Sharding, actor’lerin DDD Aggregate Root’larını temsil edebileceğini destekler. Microsoft Orleans ve Dapr ise virtual actor altyapısı ile lazy activation, passivation, reminders ve cluster dağıtımı gibi yetenekleri hazır olarak sunar.

Ancak burada önemli bir ayrım vardır: Literatürde genellikle **“Aggregate Root’ları Actor olarak modelleyebilirsiniz”** yaklaşımı önerilir. Bizim modelimiz ise **her Aggregate Root’a programlama ortamı tarafından örtük actor semantics** sağlamayı savunur. Bu, daha katı ve platform seviyesinde bir sentezdir.

#### 7. Event Sourcing ile İlişki ve Process Manager Sınırı

Bu model **Event Sourcing ile uyumludur**, ancak Event Sourcing zorunlu değildir. Aggregate state-based persistence ile de çalışabilir. Actor/Mailbox semantiği her iki persistence stratejisinde de aynı şekilde uygulanır.

Uzun süreli ve birden fazla Aggregate’i kapsayan iş süreçleri tek bir Aggregate transaction’ı içine alınmamalıdır. Bu tür süreçler **Process Manager** veya Saga olarak ayrı bir Aggregate Actor şeklinde modellenmelidir. Process Manager, kendi business identity’si, state’i ve lifecycle’ı olan durumlarda ayrı bir Actor olarak ele alınmalıdır.

#### 8. Test Stratejisi

Yaklaşımın güvenilirliği beş ayrı güvence katmanıyla sağlanır:

1. **Domain Davranış Testleri** — Business invariant’lar, child entity mutation kuralları ve event üretimi.
2. **Mimari Testler** — Entity’lerin actor olmaması, Aggregate’lerin framework bağımlılığı taşımaması, mutable collection’ların dışarı açılmaması.
3. **Runtime Contract Testleri** — Aynı Aggregate’in sıralı işlemesi, farklı Aggregate’lerin paralel çalışması, duplicate message idempotency’si, activation/passivation.
4. **Persistence ve Atomiklik Testleri** — State + Outbox + Processed Message atomikliği ve optimistic concurrency.
5. **Distributed ve Chaos Testleri** — Multi-node concurrency, partition rebalance, node crash ve hot aggregate davranışı.

Mevcut referans implementasyon ilk dört katmanı ve distributed ownership/reminder lease için sınırlı yarış testlerini kapsar. Gerçek node crash, partition rebalance ve otomatik hot aggregate mitigation senaryoları production platform katmanının sorumluluğu olarak ayrıca test edilmelidir.

#### 9. Kod Tabanı Karşılığı ve Production Sınırı

Bu makaledeki model, `ActiveAggregate` codebase’inde şu şekilde somutlaştırılmıştır:

- `ActiveAggregate.Domain` saf domain modelini, `ActiveAggregate.Runtime` ise mailbox, dispatcher, lifecycle, idempotency envelope ve Outbox işleme altyapısını taşır.
- `ActiveAggregateDispatcher` aynı Aggregate kimliği için single-reader mailbox kullanır; farklı Aggregate kimlikleri paralel çalışabilir.
- `SqliteAtomicAggregateStore`, state snapshot, version, Outbox ve Processed Message kaydını tek SQLite transaction sınırında tutar.
- `SqliteDurableReminderStore`, due reminder kayıtlarını claim/lease penceresiyle alır; stale worker completion kabul edilmez.
- `SqliteAggregateOwnershipStore`, multi-owner deployment için aggregate-key lease ve fencing token referansı sağlar.
- `ExamAttemptOutboxProjector` normal sorguları Aggregate mailbox yerine projection/read model üzerinden yürütür.
- `ExamAttemptLifecycleProcess`, birden fazla Aggregate’i kapsayabilecek uzun süreli süreçlerin ayrı bir Process Manager Aggregate olarak modellenmesini gösterir.

Bu codebase bir production ürünü değil, production-shaped reference implementation’dır. SQLite adapter varsayılan ve testli referans adapter’dır; JSON adapter obsolete/legacy durumdadır. Tam production deployment için cluster router, partition ownership rebalancing, durable broker/inbox, dead-letter policy, telemetry export ve operasyonel migration stratejisi ayrıca gerekir.

#### 10. Avantajlar, Trade-off’lar ve Riskler

**Avantajlar:**
- Consistency ve concurrency sınırlarının birleşmesi
- Tek sahiplik ve isolation garantisi
- Command sıralamasının standartlaşması
- Idempotency ve reliable event publishing’in merkezileşmesi
- Virtual lifecycle ile kaynak verimliliği

**Trade-off’lar ve Riskler:**
- Basit use case’lerde ek yük
- Actor runtime’ın kritik bileşen haline gelmesi
- Debugging zorluğu
- **Hot Aggregate** riski (mailbox derinliği artışı ve arrival rate > processing rate)

Hot Aggregate riski, özellikle yanlış Aggregate sınırları çizildiğinde ortaya çıkar.

#### 11. Ölçeklenebilirlik

Modelin en önemli ölçeklenebilirlik avantajı şudur:

**Tek bir Aggregate içinde sıralı işlem + farklı Aggregate’ler arasında yüksek paralellik.**

Örneğin sınav sisteminde 100.000 eşzamanlı aday, 100.000 bağımsız ExamAttempt Actor anlamına gelir. Her Actor kendi mailbox’ında sıralı çalışırken, farklı Actor’ler cluster genelinde paralel işlenir. Bu yapı, merkezi bir darboğaz yaratmadan doğal ölçeklenebilirlik sağlar.

#### 12. Uygulama ve Migration Stratejisi

Model üç aşamada uygulanmalıdır:

- **Opt-in**: Seçili Aggregate Root’lar Actor olarak çalıştırılır.
- **Hybrid**: Ortak dispatcher üzerinden bazıları direct, bazıları Actor üzerinden işlenir.
- **Full**: Tüm Aggregate Root’lar mantıksal Actor/Mailbox semantiğiyle çalıştırılır.

.NET’te başlangıç için lightweight custom runtime veya Microsoft Orleans tercih edilebilir.

#### 13. Sonuç

Bu makalede, Aggregate Root’lara **örtük Actor/Mailbox semantiği** sağlayan platform seviyesinde bir yaklaşımı savunduk.

Model, consistency, concurrency, ownership ve messaging sınırlarını aynı birimde birleştirerek klasik DDD’de tekrar eden runtime problemlerine daha sistematik bir çözüm sunar. Vaughn Vernon’un da belirttiği gibi, Aggregate’leri Actor olarak kullanmak DDD ile doğal bir uyum içindedir.

Bizim katkımız ise bu yaklaşımı **her Aggregate Root için örtük platform garantisi** haline getirmektir. Bu, **Aggregate-as-Actor** bilinen bir yaklaşım iken, **implicit actor semantics for every Aggregate Root** bizim daha katı ve platform odaklı sentezimizdir.

Bu model her durumda en iyi çözüm değildir. Ancak yüksek eşzamanlılık, strict ordering ve uzun vadeli dağıtık ihtiyaç duyan domain’lerde (örneğin sınav sistemleri) belirgin iş değeri üretir. Değeri, **doğru domain problemlerinde** ve **kademeli migration** ile ortaya çıkar.

#### Versiyon Geçmişi

| Versiyon | Tarih | Not |
|---|---:|---|
| 1.4 | 2026-07-22 | Codebase karşılığı, SQLite default durumu, JSON obsolete sınırı ve production eksikleri eklendi. |
| 1.3 | 2026-07-16 | Event Sourcing, Process Manager, test stratejisi ve ölçeklenebilirlik bölümleri final makaleye taşındı. |

