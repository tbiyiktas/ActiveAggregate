**Anladım.** 

Şu anda verdiğim makaleyi (1.2) ana metin olarak kabul edip, belirttiğin zayıf noktaları güçlendirerek **daha olgun ve yayıma hazır** bir versiyon hazırlıyorum.

Güçlendireceğim ana başlıklar:
- Vaughn Vernon alıntısı (daha bağlamlı ve güçlü)
- Event Sourcing ile ilişki ve ayrım
- Process Manager / Saga sınırı
- Test stratejisi (kısaca)
- Ölçeklenebilirlik (Hot Aggregate + paralel execution vurgusu)

---

### **Güncellenmiş ve Güçlendirilmiş Makale (Nihai Taslak)**

**Başlık:**  
**Aggregate Root’ları Actor’a Dönüştürmek: DDD ile Actor Model’in Platform Seviyesinde Sentezi**

#### 1. Giriş

Domain-Driven Design (DDD), karmaşık iş yazılımlarında **consistency boundary** kavramını merkeze koyar. Aggregate ve Aggregate Root, bu sınırın temel yapı taşlarıdır. Ancak klasik DDD uygulamalarında Aggregate Root’ların **çalışma zamanı davranışı** genellikle yeterince tanımlanmaz. Eşzamanlı erişim, command sıralaması, tek sahiplik, idempotency ve distributed ownership gibi konular her bounded context tarafından yeniden çözülmek zorunda kalınır.

Bu makalede, Aggregate Root’lara **programlama ortamı tarafından örtük (implicit) Actor/Mailbox semantiği** sağlayan daha katı bir yaklaşımı savunuyoruz. Bu yaklaşım, DDD’nin Aggregate modelini Actor ve Virtual Actor paradigmalarıyla platform seviyesinde sentezleyerek, consistency ve concurrency sınırlarını aynı birim üzerinde hizalamayı hedefler.

Vaughn Vernon, InfoQ’da yayınladığı makalesinde bu uyumu şu şekilde ifade etmektedir:

> “The Actor model is well-suited for DDD; with messages representing concepts in the ubiquitous language and **using aggregates as actors**, a message can directly be sent to the aggregate where business rules are applied and entities persisted.”

Bu ifade, Aggregate Root’ların Actor olarak modellenmesinin yalnızca teknik bir tercih değil, domain davranışının doğal bir çalışma zamanı modeliyle desteklenmesi gerektiğini vurgular.

#### 2. Klasik DDD’de Aggregate Root ve Concurrency Sorunları

Klasik modelde Aggregate Root’lar genellikle repository + handler akışı ile işlenir. Bu modelin temel eksiklikleri şunlardır:

- Eşzamanlı erişim kontrolsüzdür.
- Command sıralaması garanti edilmez.
- Aggregate state’inin tek sahipliği tanımlı değildir.
- Optimistic concurrency, idempotency ve event publishing her seferinde yeniden çözülür.
- Distributed ortama geçişte activation, passivation ve ownership problemleri ortaya çıkar.

Bu sorunlar, özellikle yüksek eşzamanlılık gerektiren domain’lerde ciddi riskler yaratır.

#### 3. Çözüm: Aggregate Root’lara Örtük Actor Semantiği

Önerdiğimiz modelde her Aggregate Root, programlama ortamı tarafından **örtük olarak bir Actor/Mailbox** şeklinde çalıştırılır.

Temel eşitlikler:

| Aggregate Kavramı       | Actor Model Karşılığı     |
|-------------------------|---------------------------|
| Aggregate Root          | Actor Identity            |
| Aggregate Object Graph  | Actor State               |
| Aggregate Command       | Actor Message             |
| Domain Event            | Actor Output              |
| AggregateId             | Actor Address             |

Actor semantiği domain sınıfının içine teknik altyapı olarak eklenmez. Runtime katmanı bu garantileri (serialized execution, single ownership, virtual lifecycle) sağlar.

#### 4. Temel Aksiyomlar

Model 10 temel aksiyoma dayanır:

1. Tek Sahiplik
2. Tek Giriş Noktası
3. Sıralı İşleme
4. Senkron ve Kapsüllenmiş İç Dünya
5. Kimlikle Referans
6. Atomik Mesaj
7. At-least-once + Idempotency
8. Virtual Lifecycle
9. Dış I/O Yok
10. Query Ayrımı (CQRS)

Bu aksiyomlar, Aggregate Root’un hem **consistency boundary** hem de **concurrency boundary** olmasını aynı anda sağlar.

#### 5. Gerçek Hayat Uygulaması: Sınav Çözme Sistemi (ExamAttempt)

Sınav çözme sistemi bu modelin güçlü biçimde uyduğu bir domaindir.

Her başlatılan test denemesi bağımsız bir **ExamAttempt Actor** olur. Aynı adayın cevapları sıralı işlenirken, farklı adayların denemeleri yüksek paralellikle çalışabilir.

**Temel Tasarım Kararları:**
- `ExamAttempt` Aggregate Root ve Actor’dür.
- `AttemptQuestion` sade bir Entity’dir (`internal` mutation).
- Test başladığında **ExamFormSnapshot** üretilir (canlı tanımı decoupling).
- Zaman kontrolü runtime’ın `AcceptedAtUtc` değeriyle yapılır.
- Süre bitimi **durable reminder** ile otomatik olarak tetiklenir.
- `MessageId` ile idempotency garanti edilir.
- Normal sorgular read model üzerinden yapılır.

Bu yapı, binlerce adayın eşzamanlı test çözmesini güvenli kılar.

#### 6. Literatür ve Endüstri Desteği

Aggregate Root’ların Actor olarak modellenmesi bilinen bir yaklaşımdır. Vaughn Vernon’un yukarıdaki alıntısı bu uyumu net bir şekilde ortaya koymaktadır.

Akka Cluster Sharding, actor’lerin DDD Aggregate’lerini temsil edebileceğini destekler. Microsoft Orleans ve Dapr ise virtual actor altyapısı ile lazy activation, passivation, reminders ve cluster dağıtımı gibi özellikleri hazır olarak sunar.

Ancak burada önemli bir ayrım vardır: Literatürde genellikle **“Aggregate Root’ları Actor olarak modelleyebilirsiniz”** yaklaşımı önerilir. Bizim modelimiz ise **her Aggregate Root’a programlama ortamı tarafından örtük actor semantics** sağlamayı savunur. Bu, daha katı ve platform seviyesinde bir sentezdir.

#### 7. Event Sourcing ile İlişki ve Process Manager Sınırı

Bu model **Event Sourcing ile uyumludur** ancak Event Sourcing zorunlu değildir. Aggregate state-based persistence ile de çalışabilir. Actor/Mailbox semantiği her iki persistence stratejisinde de aynı şekilde uygulanır.

Uzun süreli ve birden fazla Aggregate’i kapsayan iş süreçleri (saga, workflow) tek bir Aggregate transaction’ı içine alınmamalıdır. Bu tür süreçler **Process Manager** veya Saga olarak ayrı bir Aggregate Actor şeklinde modellenmelidir. Process Manager, kendi business identity’si, state’i ve lifecycle’ı olan durumlarda ayrı bir Actor olarak ele alınmalıdır.

#### 8. Test Stratejisi

Yaklaşımın güvenilirliği beş ayrı güvence katmanıyla sağlanır:

1. **Domain Davranış Testleri** — Business invariant’lar, child entity mutation kuralları, event üretimi.
2. **Mimari Testler** — Entity’lerin actor olmaması, Aggregate’lerin framework bağımlılığı taşımaması, mutable collection’ların dışarı açılmaması.
3. **Runtime Contract Testleri** — Aynı Aggregate’in sıralı işlemesi, farklı Aggregate’lerin paralel çalışması, duplicate message idempotency’si, activation/passivation.
4. **Persistence ve Atomiklik Testleri** — State + Outbox + Processed Message atomikliği, optimistic concurrency.
5. **Distributed ve Chaos Testleri** — Multi-node concurrency, partition rebalance, node crash, hot aggregate davranışı.

#### 9. Avantajlar, Trade-off’lar ve Riskler

**Avantajlar:**
- Consistency ve concurrency sınırlarının birleşmesi
- Tek sahiplik ve isolation
- Command sıralamasının standartlaşması
- Idempotency ve reliable event publishing’in merkezileşmesi
- Virtual lifecycle ile kaynak verimliliği

**Trade-off’lar ve Riskler:**
- Basit use case’lerde ek yük
- Actor runtime’ın kritik hale gelmesi
- Debugging zorluğu
- **Hot Aggregate** riski

Hot Aggregate, mailbox derinliği sürekli artarken arrival rate’in processing rate’i aşması durumunda oluşur. Bu risk, yanlış Aggregate sınırları çizildiğinde daha sık görülür.

#### 10. Ölçeklenebilirlik

Modelin en önemli ölçeklenebilirlik avantajı şudur:

**Tek bir Aggregate içinde sıralı işlem + farklı Aggregate’ler arasında yüksek paralellik.**

Örneğin sınav sisteminde:
- 100.000 eşzamanlı aday = 100.000 bağımsız ExamAttempt Actor
- Her Actor kendi mailbox’ında sıralı çalışırken, farklı Actor’ler cluster genelinde paralel işlenir.

Bu yapı, merkezi bir “ExamSessionActor” gibi darboğaz yaratmadan doğal ölçeklenebilirlik sağlar. Hot Aggregate riski, her Aggregate’in kendi sınırında izole edilmesiyle büyük ölçüde azaltılır.

#### 11. Uygulama ve Migration Stratejisi

Model üç aşamada uygulanmalıdır:

- **Opt-in**: Seçili Aggregate’ler Actor olarak çalıştırılır.
- **Hybrid**: Ortak dispatcher üzerinden bazıları direct, bazıları Actor üzerinden işlenir.
- **Full**: Tüm Aggregate Root’lar mantıksal Actor/Mailbox semantiğiyle çalıştırılır.

.NET’te başlangıç için lightweight custom runtime veya Microsoft Orleans tercih edilebilir.

#### 12. Sonuç

Bu makalede, Aggregate Root’lara **örtük Actor/Mailbox semantiği** sağlayan platform seviyesinde bir yaklaşımı savunduk.

Model, consistency, concurrency, ownership ve messaging sınırlarını aynı birimde birleştirerek klasik DDD’de tekrar eden runtime problemlerine daha sistematik bir çözüm sunar. Vaughn Vernon’un da belirttiği gibi, Aggregate’leri Actor olarak kullanmak DDD ile doğal bir uyum içindedir. Bizim katkımız ise bu yaklaşımı **her Aggregate Root için örtük platform garantisi** haline getirmektir.

Bu model her durumda en iyi çözüm değildir. Ancak yüksek eşzamanlılık, strict ordering ve uzun vadeli dağıtık ihtiyaç duyan domain’lerde (örneğin sınav sistemleri) belirgin iş değeri üretir.

**Aggregate-as-Actor** bilinen bir yaklaşımdır.  
**Her Aggregate Root’a implicit actor semantics sağlamak** ise bizim daha katı ve platform odaklı sentezimizdir.

---

**Bu versiyon** artık şu noktalarda daha güçlüdür:
- Vaughn Vernon alıntısı bağlamlı ve etkili
- Event Sourcing ayrımı net
- Process Manager sınırı eklenmiş
- Test stratejisi özetlenmiş
- Ölçeklenebilirlik bölümü güçlendirilmiş (paralel execution vurgusu)

İstersen bu haliyle **son düzenlemeleri** yapıp finalize edelim.